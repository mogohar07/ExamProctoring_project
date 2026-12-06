using System.Net;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Sprint 3: the "missed" list and performance tracking; Phase 9: MCQ-only results too are shown only after the
// instructor's release (TL-F, U-11; this replaced the instant results of D4).
public sealed partial class StudentExamTests
{
    [Fact]
    public async Task McqOnlyExam_StaysHiddenAfterSubmit_UntilTheInstructorReleases_ThenShowsTheScoreWithoutAnswerKeys()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var exam = NewOpenExam(instructor.Id);
        var q1 = McqQuestion(exam.Id, 1, 2, correct: [true, false]);
        var q2 = McqQuestion(exam.Id, 2, 3, correct: [false, true]);
        await SaveAsync(exam, student.Id, [q1, q2]);

        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{q1.Question.Id}", token,
            new { selectedOptionIds = new[] { q1.Options[0].Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{q2.Question.Id}", token,
            new { selectedOptionIds = new[] { q2.Options[0].Id } })).StatusCode);

        // Graded automatically on submit (U-11), but not shown: the instructor must release the results first.
        var submitted = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token))).RootElement;
        Assert.False(submitted.GetProperty("resultAvailable").GetBoolean());
        var mobile = (await _api.LoginAsync(student)).AccessToken;
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/result", mobile), HttpStatusCode.NotFound, ErrorCodes.ResultNotAvailable)) { }
        var hiddenList = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/results", mobile))).RootElement.GetProperty("items");
        Assert.DoesNotContain(hiddenList.EnumerateArray(), r => r.GetProperty("attemptId").GetGuid() == attemptId);
        var hiddenItem = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{exam.Id}", mobile))).RootElement;
        Assert.False(hiddenItem.GetProperty("resultAvailable").GetBoolean());
        var performance = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/performance", mobile))).RootElement;
        Assert.Equal(0, performance.GetProperty("official").GetProperty("results").GetInt32());

        var instructorToken = (await _api.LoginAsync(instructor)).AccessToken;
        using (factory.Clock.Advance(TimeSpan.FromMinutes(61)))
        {
            // Once the exam has ended, the instructor dashboard counts an MCQ-only exam as waiting for release.
            var dashboard = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", instructorToken))).RootElement;
            Assert.Equal(1, dashboard.GetProperty("examsAwaitingRelease").GetInt32());
            using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/result", mobile), HttpStatusCode.NotFound, ErrorCodes.ResultNotAvailable)) { }

            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam.Id}/results/release", instructorToken)).StatusCode);

            // Readable now, also from a mobile session, with no correct options in the response.
            var response = await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/result", mobile);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("isCorrect", body, StringComparison.OrdinalIgnoreCase);
            var summary = JsonDocument.Parse(body).RootElement.GetProperty("summary");
            Assert.Equal(2m, summary.GetProperty("score").GetDecimal());
            Assert.Equal(5m, summary.GetProperty("maxScore").GetDecimal());
            Assert.Equal("released", summary.GetProperty("releaseMode").GetString());

            var list = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/results", mobile))).RootElement.GetProperty("items");
            Assert.Contains(list.EnumerateArray(), r => r.GetProperty("attemptId").GetGuid() == attemptId);
            var item = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{exam.Id}", mobile))).RootElement;
            Assert.True(item.GetProperty("resultAvailable").GetBoolean());
            var after = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", instructorToken))).RootElement;
            Assert.Equal(0, after.GetProperty("examsAwaitingRelease").GetInt32());
        }
    }

    // U-11: MCQ-only results submitted before the release rule and never released stay hidden; nothing releases them.
    [Fact]
    public async Task McqOnlyExam_GradedButNeverReleased_StaysHidden_EvenAfterTheExamEnds()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var exam = NewOpenExam(instructor.Id);
        var q = McqQuestion(exam.Id, 1, 2, correct: [true, false]);
        await SaveAsync(exam, student.Id, [q]);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{q.Question.Id}", token, new { selectedOptionIds = new[] { q.Options[0].Id } });
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token);

        using (factory.Clock.Advance(TimeSpan.FromDays(30)))
        {
            using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/result", token), HttpStatusCode.NotFound, ErrorCodes.ResultNotAvailable)) { }
            var item = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{exam.Id}", token))).RootElement;
            Assert.False(item.GetProperty("resultAvailable").GetBoolean());
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ExamProctoring.Infrastructure.Persistence.AppDbContext>();
        Assert.Null(await db.Exams.Where(e => e.Id == exam.Id).Select(e => e.ResultsPublishedAt).SingleAsync(Ct));
    }

    [Fact]
    public async Task ExamWithEssayOrCode_KeepsTheReleaseStep()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement.GetProperty("id").GetGuid();

        var submitted = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token))).RootElement;
        Assert.False(submitted.GetProperty("resultAvailable").GetBoolean());
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/result", token), HttpStatusCode.NotFound, ErrorCodes.ResultNotAvailable)) { }
        var item = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{seeded.ExamId}", token))).RootElement;
        Assert.False(item.GetProperty("resultAvailable").GetBoolean());
    }

    [Fact]
    public async Task MissedExams_AreListedSeparately_AndCountedOnTheDashboard_AndPerformanceTracksResults()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);

        // An exam that ended without the student starting it.
        var missed = NewOpenExam(instructor.Id);
        missed.StartsAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddHours(-3);
        await SaveAsync(missed, student.Id, [McqQuestion(missed.Id, 1, 1, correct: [true, false])]);

        // An MCQ-only exam the student takes and answers correctly (100%, visible once the instructor releases it).
        var taken = NewOpenExam(instructor.Id);
        var q = McqQuestion(taken.Id, 1, 2, correct: [true, false]);
        await SaveAsync(taken, student.Id, [q]);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(taken.Id, token))).RootElement.GetProperty("id").GetGuid();
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{q.Question.Id}", token, new { selectedOptionIds = new[] { q.Options[0].Id } });
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token);

        var missedList = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/exams?filter=missed", token))).RootElement.GetProperty("items");
        Assert.Equal([missed.Id], missedList.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
        var completed = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/exams?filter=completed", token))).RootElement.GetProperty("items");
        Assert.Equal([taken.Id], completed.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));

        var dashboard = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/dashboard", token))).RootElement;
        Assert.Equal(1, dashboard.GetProperty("missedExams").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("completedExams").GetInt32());

        var mobile = (await _api.LoginAsync(student)).AccessToken;
        var instructorToken = (await _api.LoginAsync(instructor)).AccessToken;
        var beforeRelease = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/performance", mobile))).RootElement;
        Assert.Equal(0, beforeRelease.GetProperty("official").GetProperty("results").GetInt32());

        using (factory.Clock.Advance(TimeSpan.FromMinutes(61)))
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{taken.Id}/results/release", instructorToken)).StatusCode);

            var performance = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/performance", mobile))).RootElement;
            Assert.Equal(1, performance.GetProperty("official").GetProperty("results").GetInt32());
            Assert.Equal(100m, performance.GetProperty("official").GetProperty("averagePercent").GetDecimal());
            Assert.Equal(1, performance.GetProperty("missedExams").GetInt32());
            var point = Assert.Single(performance.GetProperty("timeline").EnumerateArray());
            Assert.Equal(attemptId, point.GetProperty("attemptId").GetGuid());
            Assert.Equal(JsonValueKind.Null, performance.GetProperty("official").GetProperty("recentChange").ValueKind);
            Assert.Single(performance.GetProperty("bySubject").EnumerateArray());
        }

        // Instructors cannot read it.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/me/performance", instructorToken)).StatusCode);
    }
}
