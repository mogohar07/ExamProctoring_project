using System.Net;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Users;
using ExamProctoring.IntegrationTests.TestSupport;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Exam monitoring with the AI service (POST /api/attempts/{id}/frames, contract §4b). Uses FakeFrameAnalyzer and
// FakeFaceService: several frames make an incident, never one; incidents count as warnings like browser events; the AI
// service failing never counts against the student; the random identity check records a confirmed mismatch.
public sealed partial class StudentExamTests
{
    private TimeSpan _frameClock;

    [Fact]
    public async Task Frames_RecordIncidents_OnlyWhenSeenInSeveralFramesInARow()
    {
        factory.Frames.Enabled = true;
        try
        {
            var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
            var student = await _api.CreateUserAsync(RoleNames.Student);
            var exam = NewOpenExam(instructorUser.Id);
            await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
            var token = (await WebLoginAsync(student)).AccessToken;
            var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();
            var view = (await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token))).RootElement;
            Assert.Equal(5, view.GetProperty("frameIntervalSeconds").GetInt32());

            // One frame without a face is nothing; the second in a row is NoFaceDetected (a warning).
            var first = await FrameAsync(attemptId, token, "NOFACE");
            Assert.True(first.GetProperty("analyzed").GetBoolean());
            Assert.Empty(first.GetProperty("incidents").EnumerateArray());
            Assert.Equal(5, first.GetProperty("nextFrameSeconds").GetInt32());
            Assert.Equal(0, first.GetProperty("state").GetProperty("warningCount").GetInt32());
            var second = await FrameAsync(attemptId, token, "NOFACE");
            Assert.Equal(["NoFaceDetected"], Incidents(second));
            Assert.Equal(1, second.GetProperty("state").GetProperty("warningCount").GetInt32());

            // A frame sent too soon is not analysed.
            var soon = (await JsonAsync(await PhotoAsync($"/api/attempts/{attemptId}/frames", token, TestImages.Face("PHONE")))).RootElement;
            Assert.False(soon.GetProperty("analyzed").GetBoolean());

            // A phone in two of three frames; two people in two frames in a row.
            Assert.Empty(Incidents(await FrameAsync(attemptId, token, "PHONE")));
            Assert.Empty(Incidents(await FrameAsync(attemptId, token, "FACE")));
            Assert.Equal(["PhoneDetected"], Incidents(await FrameAsync(attemptId, token, "PHONE")));
            Assert.Empty(Incidents(await FrameAsync(attemptId, token, "TWOFACES")));
            Assert.Equal(["MultipleFacesDetected"], Incidents(await FrameAsync(attemptId, token, "TWOFACES")));

            // The gaze baseline is measured on the first frames with one face and then sent with every frame.
            factory.Frames.BaselinesReceived.Clear();
            for (var i = 0; i < 3; i++)
                await FrameAsync(attemptId, token, "FACE");
            Assert.NotNull(factory.Frames.BaselinesReceived[^1]);
            Assert.Empty(Incidents(await FrameAsync(attemptId, token, "LEFT")));
            Assert.Empty(Incidents(await FrameAsync(attemptId, token, "LEFT")));
            var away = await FrameAsync(attemptId, token, "LEFT");
            Assert.Equal(["LookingAway"], Incidents(away));
            Assert.Equal(4, away.GetProperty("state").GetProperty("warningCount").GetInt32());

            // The instructor sees them as incidents from the server, the phone with the service's confidence. (The login
            // uses the real time: a token issued at the moved test clock would not be valid yet.)
            factory.Clock.Advance(TimeSpan.Zero);
            var instructor = (await _api.LoginAsync(instructorUser)).AccessToken;
            var items = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/incidents?attemptId={attemptId}", instructor))).RootElement.GetProperty("items");
            Assert.Equal(["LookingAway", "MultipleFacesDetected", "NoFaceDetected", "PhoneDetected"],
                items.EnumerateArray().Select(i => i.GetProperty("type").GetString()!).Order());
            Assert.All(items.EnumerateArray(), i => Assert.Equal("Server", i.GetProperty("source").GetString()));
            Assert.Equal(0.83m, items.EnumerateArray().Single(i => i.GetProperty("type").GetString() == "PhoneDetected").GetProperty("confidence").GetDecimal());

            // The AI service failing is never held against the student.
            using (await AssertProblemAsync(await FrameResponseAsync(attemptId, token, "DOWN"), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiServiceUnavailable)) { }
            using (await AssertProblemAsync(await FrameResponseAsync(attemptId, token, "DOWN"), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiServiceUnavailable)) { }
            Assert.Equal(4, (await FrameAsync(attemptId, token, "FACE")).GetProperty("state").GetProperty("warningCount").GetInt32());
        }
        finally
        {
            factory.Frames.Enabled = false;
            factory.Clock.Advance(TimeSpan.Zero).Dispose();
            _frameClock = TimeSpan.Zero;
        }
    }

    [Fact]
    public async Task Frames_AreForTheStudentsOwnOpenAttempt_FromTheWebsite_WithAValidImage()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var stranger = await _api.CreateUserAsync(RoleNames.Student);
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var exam = NewOpenExam(instructor.Id);
        await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();
        var path = $"/api/attempts/{attemptId}/frames";

        // Off by default: the page does not turn the camera on, and a frame is refused.
        var view = (await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token))).RootElement;
        Assert.Equal(JsonValueKind.Null, view.GetProperty("frameIntervalSeconds").ValueKind);
        using (await AssertProblemAsync(await PhotoAsync(path, token, TestImages.Face()), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiNotConfigured)) { }

        factory.Frames.Enabled = true;
        try
        {
            var strangerToken = (await WebLoginAsync(stranger)).AccessToken;
            using (await AssertProblemAsync(await PhotoAsync(path, strangerToken, TestImages.Face()), HttpStatusCode.NotFound, ErrorCodes.AttemptNotFound)) { }
            var mobile = (await _api.LoginAsync(student)).AccessToken;
            using (await AssertProblemAsync(await PhotoAsync(path, mobile, TestImages.Face(), web: false), HttpStatusCode.Forbidden, ErrorCodes.WebClientRequired)) { }
            using (await AssertProblemAsync(await PhotoAsync(path, token, TestImages.WebP()), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

            await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token);
            using (await AssertProblemAsync(await PhotoAsync(path, token, TestImages.Face()), HttpStatusCode.Conflict, ErrorCodes.AttemptClosed)) { }
        }
        finally
        {
            factory.Frames.Enabled = false;
        }
    }

    [Fact]
    public async Task Frames_RandomIdentityCheck_RecordsAConfirmedMismatchOnly()
    {
        factory.Frames.Enabled = true;
        factory.Faces.Enabled = true;
        try
        {
            var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
            var student = await _api.CreateUserAsync(RoleNames.Student);
            var exam = NewOpenExam(instructorUser.Id);
            await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
            var token = (await WebLoginAsync(student)).AccessToken;
            Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/face", token, TestImages.Face())).StatusCode);
            Assert.True((await JsonAsync(await PhotoAsync($"/api/exams/{exam.Id}/identity-verification", token, TestImages.Face()))).RootElement
                .GetProperty("verified").GetBoolean());
            var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();

            // Within the first 5 minutes the check runs once, at a random moment: after 5 minutes it has surely run.
            await FrameAsync(attemptId, token, "FACE");
            _frameClock += TimeSpan.FromMinutes(5);
            var calls = factory.Faces.Calls;
            Assert.Empty(Incidents(await FrameAsync(attemptId, token, "FACE")));
            Assert.Equal(calls + 1, factory.Faces.Calls);

            // In the next interval another person appears: the first mismatch is confirmed on the next frame.
            _frameClock += TimeSpan.FromMinutes(5);
            Assert.Empty(Incidents(await FrameAsync(attemptId, token, "OTHER")));
            var confirmed = await FrameAsync(attemptId, token, "OTHER");
            Assert.Equal(["IdentityMismatch"], Incidents(confirmed));

            // The browser can't send it.
            using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "IdentityMismatch" }),
                HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        }
        finally
        {
            factory.Frames.Enabled = false;
            factory.Faces.Enabled = false;
            factory.Clock.Advance(TimeSpan.Zero).Dispose();
            _frameClock = TimeSpan.Zero;
        }
    }

    // Each frame 6 seconds after the previous one (the API analyses at most one frame per 2 seconds per attempt).
    private async Task<JsonElement> FrameAsync(Guid attemptId, string token, string marker)
    {
        var response = await FrameResponseAsync(attemptId, token, marker);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).RootElement;
    }

    private async Task<HttpResponseMessage> FrameResponseAsync(Guid attemptId, string token, string marker)
    {
        _frameClock += TimeSpan.FromSeconds(6);
        factory.Clock.Advance(_frameClock);
        return await PhotoAsync($"/api/attempts/{attemptId}/frames", token, TestImages.Face(marker));
    }

    private static List<string> Incidents(JsonElement frame) =>
        frame.GetProperty("incidents").EnumerateArray().Select(i => i.GetString()!).ToList();
}
