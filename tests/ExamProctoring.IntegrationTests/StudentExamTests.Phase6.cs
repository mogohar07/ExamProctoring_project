using System.Net;
using System.Text.Json;
using ExamProctoring.Application.CodeExecution;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Proctoring;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Proctoring;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Code execution (through the stand-in for the external service), AI starter code without a provider, and proctoring.
public sealed partial class StudentExamTests
{
    [Fact]
    public async Task CodeExecution_WhenNotConfigured_SaysSo_AndCodeIsLeftForTheInstructor()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement.GetProperty("id").GetGuid();

        var status = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/code-execution/status", token))).RootElement;
        Assert.False(status.GetProperty("enabled").GetBoolean());
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}/run", token, new { code = "sum", language = "python" }),
            HttpStatusCode.ServiceUnavailable, ErrorCodes.CodeExecutionUnavailable)) { }

        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}", token, new { code = "sum", language = "python" });
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token);
        await using var scope = factory.Services.CreateAsyncScope();
        var answer = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AttemptAnswers.AsNoTracking()
            .SingleAsync(a => a.AttemptId == attemptId && a.QuestionId == seeded.CodeId, Ct);
        Assert.Equal(CodeGradingStatuses.Manual, answer.CodeGradingStatus);
        Assert.Null(answer.AwardedMarks);
    }

    [Fact]
    public async Task CodeAnswers_AreScoredFromEveryTest_AndStudentsRunOnlyTheVisibleOnes()
    {
        factory.CodeRunner.Enabled = true;
        try
        {
            var student = await _api.CreateUserAsync(RoleNames.Student);
            var seeded = await SeedOpenExamAsync(student.Id);
            var token = (await WebLoginAsync(student)).AccessToken;
            var attemptId = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement.GetProperty("id").GetGuid();

            var runResponse = await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}/run", token, new { code = "sum", language = "python" });
            Assert.Equal(HttpStatusCode.OK, runResponse.StatusCode);
            var runRaw = await runResponse.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(HiddenInput, runRaw);
            var run = JsonDocument.Parse(runRaw).RootElement;
            Assert.Equal(1, run.GetProperty("total").GetInt32());
            Assert.Equal(1, run.GetProperty("passed").GetInt32());
            Assert.Equal("3\n", run.GetProperty("tests")[0].GetProperty("actualOutput").GetString());

            using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}/run", token, new { code = "sum", language = "java" }),
                HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
            var compileError = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}/run", token, new { code = "compile-error", language = "cpp" }))).RootElement;
            Assert.Equal("CompileError", compileError.GetProperty("tests")[0].GetProperty("outcome").GetString());

            // The instructor checks the question against every test, hidden ones included.
            var instructor = (await _api.LoginAsync(seeded.Instructor)).AccessToken;
            var instructorRun = (await JsonAsync(await SendAsync(HttpMethod.Post, $"/api/questions/{seeded.CodeId}/run", instructor, new { code = "sum", language = "python" }))).RootElement;
            Assert.Equal(2, instructorRun.GetProperty("total").GetInt32());
            Assert.True(instructorRun.GetProperty("tests")[1].GetProperty("isHidden").GetBoolean());

            await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}", token, new { code = "sum", language = "python" });
            await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token);

            await using (var scope = factory.Services.CreateAsyncScope())
                Assert.True(await scope.ServiceProvider.GetRequiredService<CodeGradingService>().GradeQueuedAsync(100, Ct) >= 1);

            var review = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/review", instructor))).RootElement;
            var code = review.GetProperty("answers").EnumerateArray().Single(a => a.GetProperty("questionId").GetGuid() == seeded.CodeId);
            Assert.Equal("Graded", code.GetProperty("codeGradingStatus").GetString());
            Assert.Equal(1, code.GetProperty("codeTestsPassed").GetInt32());
            Assert.Equal(2, code.GetProperty("codeTestsTotal").GetInt32());
            // 4 marks x half of the test weight.
            Assert.Equal(2, code.GetProperty("awardedMarks").GetDecimal());
        }
        finally
        {
            factory.CodeRunner.Enabled = false;
        }
    }

    [Fact]
    public async Task StarterCode_WithoutAnAiProvider_IsReportedAsNotConfigured()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var instructor = (await _api.LoginAsync(seeded.Instructor)).AccessToken;

        var status = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/ai/status", instructor))).RootElement;
        Assert.False(status.GetProperty("starterCode").GetProperty("enabled").GetBoolean());
        Assert.Equal("Disabled", status.GetProperty("starterCode").GetProperty("provider").GetString());

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/questions/{seeded.CodeId}/starter-code", instructor, new { language = "python" }),
            HttpStatusCode.ServiceUnavailable, ErrorCodes.AiNotConfigured)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/questions/{seeded.EssayId}/starter-code", instructor, new { language = "python" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/questions/{seeded.CodeId}/starter-code", instructor, new { language = "java" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        var studentToken = (await _api.LoginAsync(student)).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/questions/{seeded.CodeId}/starter-code", studentToken, new { language = "python" })).StatusCode);
    }

    [Fact]
    public async Task ProctoringWarnings_TerminateTheAttemptAtTheLimit_AndTheInstructorReviewsThem()
    {
        var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructorUser.Id);
        exam.WarningLimit = 3;
        var mcq = McqQuestion(exam.Id, 1, 2, correct: [true, false]);
        await SaveAsync(exam, student.Id, [mcq]);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{mcq.Question.Id}", token, new { selectedOptionIds = new[] { mcq.Options[0].Id } });

        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "HeartbeatMissed" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "Sneezing" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        // Events come from the website only.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "FullscreenExit" })).StatusCode);

        var first = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token,
            new { type = "TabOrWindowSwitch", occurredAt = DateTimeOffset.UtcNow, details = "visibilitychange" }))).RootElement;
        Assert.Equal(1, first.GetProperty("warningCount").GetInt32());
        Assert.Equal(3, first.GetProperty("warningLimit").GetInt32());
        Assert.False(first.GetProperty("terminated").GetBoolean());
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "fullscreenexit" });
        var third = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "MultipleFacesDetected" }))).RootElement;
        Assert.True(third.GetProperty("terminated").GetBoolean());
        Assert.Equal("Terminated", third.GetProperty("status").GetString());

        using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{mcq.Question.Id}", token, new { selectedOptionIds = new[] { mcq.Options[1].Id } }),
            HttpStatusCode.Conflict, ErrorCodes.AttemptClosed)) { }
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "FullscreenExit" }),
            HttpStatusCode.Conflict, ErrorCodes.AttemptClosed)) { }

        // The saved answers of a terminated attempt are graded.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct);
            Assert.Equal(AttemptStatus.Terminated, row.Status);
            Assert.Equal(GradingStatus.Graded, row.GradingStatus);
            Assert.Equal(2, row.TotalScore);
        }

        var instructor = (await _api.LoginAsync(instructorUser)).AccessToken;
        var incidents = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/incidents?examId={exam.Id}", instructor))).RootElement;
        Assert.Equal(3, incidents.GetProperty("totalCount").GetInt32());
        var tabSwitch = incidents.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("type").GetString() == "TabOrWindowSwitch");
        Assert.Equal("visibilitychange", tabSwitch.GetProperty("details").GetString());
        Assert.Equal("Pending", tabSwitch.GetProperty("decision").GetString());
        var incidentId = tabSwitch.GetProperty("id").GetGuid();

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/incidents/{incidentId}/decision", instructor, new { decision = "Pending" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        var decided = (await JsonAsync(await SendAsync(HttpMethod.Put, $"/api/incidents/{incidentId}/decision", instructor, new { decision = "Dismissed", note = "Fire alarm." }))).RootElement;
        Assert.Equal("Dismissed", decided.GetProperty("decision").GetString());

        // Integrity: 3 + 5 (the dismissed 3 no longer counts).
        var integrity = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/exams/{exam.Id}/integrity", instructor))).RootElement;
        var attemptRow = Assert.Single(integrity.GetProperty("attempts").EnumerateArray());
        Assert.Equal(8, attemptRow.GetProperty("integrityScore").GetInt32());
        Assert.Equal("Low", attemptRow.GetProperty("riskLevel").GetString());
        Assert.Equal(3, attemptRow.GetProperty("warningCount").GetInt32());
        Assert.Equal(2, attemptRow.GetProperty("pendingReview").GetInt32());

        // Nobody else sees them: other instructors (404) and students (403).
        var stranger = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/incidents/{incidentId}", stranger)).StatusCode);
        Assert.Equal(0, (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/incidents?examId={exam.Id}", stranger))).RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/incidents", token)).StatusCode);

        await using var auditScope = factory.Services.CreateAsyncScope();
        Assert.True(await auditScope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLog
            .AnyAsync(e => e.Action == "proctoring.review_incident" && e.TargetId == incidentId.ToString(), Ct));
    }

    [Fact]
    public async Task MissedHeartbeats_AreRecorded_ButAreNotWarnings()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var token = (await WebLoginAsync(student)).AccessToken;
        var started = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement;
        var attemptId = started.GetProperty("id").GetGuid();
        Assert.Equal(15, started.GetProperty("heartbeatIntervalSeconds").GetInt32());

        var beat = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/heartbeat", token))).RootElement;
        Assert.Equal(0, beat.GetProperty("warningCount").GetInt32());

        using (factory.Clock.Advance(TimeSpan.FromMinutes(3)))
        {
            var late = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/heartbeat", token))).RootElement;
            Assert.Equal(0, late.GetProperty("warningCount").GetInt32());
            Assert.Equal("InProgress", late.GetProperty("status").GetString());
        }

        using (factory.Clock.Advance(TimeSpan.FromMinutes(6)))
        {
            await using var scope = factory.Services.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ProctoringService>().FlagSilentAttemptsAsync(Ct) >= 1);
        }

        await using var check = factory.Services.CreateAsyncScope();
        var events = await check.ServiceProvider.GetRequiredService<AppDbContext>().ProctoringEvents.AsNoTracking()
            .Where(e => e.AttemptId == attemptId).ToListAsync(Ct);
        Assert.Equal(2, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(ProctoringEventType.HeartbeatMissed, e.EventType);
            Assert.Equal(ProctoringEventSource.Server, e.Source);
            Assert.False(e.CountedAsWarning);
        });
    }
}
