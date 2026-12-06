using System.Net;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Phase 13: the "terminated" exam state for students, the instructor's alert when an attempt is terminated, and AI
// detections (phone, spoofing) with the service's confidence and evidence reference.
public sealed partial class StudentExamTests
{
    [Fact]
    public async Task ATerminatedAttempt_IsListedAsTerminated_AndTheInstructorIsAlertedOnce()
    {
        var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructorUser.Id);
        exam.WarningLimit = 2;
        var mcq = McqQuestion(exam.Id, 1, 2, correct: [true, false]);
        await SaveAsync(exam, student.Id, [mcq]);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();

        Assert.Empty(await ListedAsync(token, "terminated"));
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "TabOrWindowSwitch" });
        Assert.Empty(await AlertsAsync(attemptId));
        var last = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "PhoneDetected", confidence = 0.91 }))).RootElement;
        Assert.True(last.GetProperty("terminated").GetBoolean());

        Assert.Equal([exam.Id], await ListedAsync(token, "terminated"));
        Assert.Contains(exam.Id, await ListedAsync(token, "completed"));
        Assert.DoesNotContain(exam.Id, await ListedAsync(token, "available"));
        var dashboard = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/dashboard", token))).RootElement;
        Assert.Equal(1, dashboard.GetProperty("terminatedExams").GetInt32());
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, "/api/student/exams?filter=cheated", token), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        // The instructor who manages the exam gets one alert naming the attempt; the student is told separately.
        var alert = Assert.Single(await AlertsAsync(attemptId));
        Assert.Equal(instructorUser.Id, alert.UserId);
        Assert.Equal(exam.Id, alert.ExamId);
        Assert.Contains("2 proctoring warning", alert.Body);
        var instructor = (await _api.LoginAsync(instructorUser)).AccessToken;
        var inbox = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications", instructor))).RootElement;
        Assert.Contains(inbox.GetProperty("items").EnumerateArray(), n => n.GetProperty("type").GetString() == NotificationTypes.ProctoringAlert);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notifications
            .CountAsync(n => n.AttemptId == attemptId && n.Type == NotificationTypes.AttemptTerminated && n.UserId == student.Id, Ct));
    }

    [Fact]
    public async Task AiDetections_KeepTheConfidenceAndEvidenceReference_ForTheInstructorOnly()
    {
        var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructorUser.Id);
        var mcq = McqQuestion(exam.Id, 1, 1, correct: [true, false]);
        await SaveAsync(exam, student.Id, [mcq]);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();

        foreach (var invalid in new object[]
                 {
                     new { type = "PhoneDetected", confidence = 1.5 },
                     new { type = "PhoneDetected", confidence = -0.1 },
                     new { type = "SpoofSuspected", evidenceReference = new string('e', 301) },
                     new { type = "SpoofSuspected", evidenceReference = "snap\n1" },
                 })
            using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, invalid), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        var state = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token,
            new { type = "SpoofSuspected", confidence = 0.8765, evidenceReference = " ai-snap-42 ", details = "liveness" }))).RootElement;
        Assert.Equal(1, state.GetProperty("warningCount").GetInt32());
        // The student's answer never carries the AI scores.
        Assert.False(state.TryGetProperty("confidence", out _));
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "PhoneDetected" });

        var instructor = (await _api.LoginAsync(instructorUser)).AccessToken;
        var items = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/incidents?attemptId={attemptId}", instructor))).RootElement.GetProperty("items");
        var spoof = items.EnumerateArray().Single(i => i.GetProperty("type").GetString() == "SpoofSuspected");
        Assert.Equal(0.877m, spoof.GetProperty("confidence").GetDecimal());
        Assert.Equal("ai-snap-42", spoof.GetProperty("evidenceReference").GetString());
        Assert.Equal(5, spoof.GetProperty("weight").GetInt32());
        var phone = items.EnumerateArray().Single(i => i.GetProperty("type").GetString() == "PhoneDetected");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, phone.GetProperty("confidence").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, phone.GetProperty("evidenceReference").ValueKind);

        var stranger = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/incidents/{spoof.GetProperty("id").GetGuid()}", stranger)).StatusCode);
    }

    private async Task<List<Guid>> ListedAsync(string token, string filter)
    {
        var list = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams?filter={filter}&pageSize=100", token))).RootElement;
        return [.. list.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid())];
    }

    private async Task<List<Notification>> AlertsAsync(Guid attemptId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Where(n => n.AttemptId == attemptId && n.Type == NotificationTypes.ProctoringAlert).ToListAsync(Ct);
    }
}
