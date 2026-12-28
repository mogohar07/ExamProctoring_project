using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using ExamProctoring.Application.AiProctoring;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Proctoring;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Proctoring;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// The Examora AI service (docs/EXAMORA_AI_INTEGRATION.md): the live pre-exam check, exam monitoring, the signed webhook,
// the warning limit, evidence copies, reconciliation, staff actions and the choice of an instance. Uses
// FakeAiProctoringClient; the background jobs are run by the tests.
public sealed partial class StudentExamTests
{
    private sealed record AiExam(Exam Exam, ApplicationUser Instructor, ApplicationUser Student, string Token)
    {
        public string PreExam => $"/api/exams/{Exam.Id}/pre-exam";
    }

    private async Task<AiExam> SeedAiExamAsync(int warningLimit = 20)
    {
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructor.Id);
        exam.WarningLimit = warningLimit;
        await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
        return new AiExam(exam, instructor, student, (await WebLoginAsync(student)).AccessToken);
    }

    // The whole way into a monitored attempt: card, consent, a passed pre-exam, the attempt and its monitoring session.
    private async Task<(AiExam Exam, Guid AttemptId, FakeAiSession Monitoring)> StartMonitoredAttemptAsync(int warningLimit = 20)
    {
        var ai = await SeedAiExamAsync(warningLimit);
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face())).StatusCode);
        await ConsentAsync(ai);
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
        var preExam = factory.AiProctoring.Latest(AiSessionKind.PreExam);
        preExam.Final = preExam.PreExamFinal(passed: true);
        Assert.True((await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement.GetProperty("verified").GetBoolean());
        var attemptId = (await JsonAsync(await StartAsync(ai.Exam.Id, ai.Token))).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/monitoring", ai.Token)).StatusCode);
        return (ai, attemptId, factory.AiProctoring.Latest(AiSessionKind.Monitoring));
    }

    private Task<HttpResponseMessage> ConsentAsync(AiExam ai) =>
        Web(HttpMethod.Post, $"/api/exams/{ai.Exam.Id}/consent", ai.Token, new { accepted = true });

    // Sends an event exactly as the AI service does: the raw JSON body and its signature, no token.
    private async Task<HttpResponseMessage> WebhookAsync(string name, JsonObject data, string? deliveryId = null, string? signature = "valid")
    {
        var body = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["event"] = name,
            ["delivery_id"] = deliveryId ?? Guid.NewGuid().ToString("N"),
            ["sent_at"] = "2026-12-28T08:00:00+00:00",
            ["data"] = data.DeepClone(),
        }.ToJsonString());
        return await RawWebhookAsync(body, signature == "valid" ? AiWebhookSignature.Compute(body, ApiFactory.AiWebhookSecret) : signature);
    }

    private Task<HttpResponseMessage> RawWebhookAsync(byte[] body, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/ai/events") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (signature is not null)
            request.Headers.Add("X-Examora-Signature", signature);
        return factory.CreateClient().SendAsync(request, Ct);
    }

    private async Task JobAsync(Func<AiProctoringJobs, Task> run)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await run(scope.ServiceProvider.GetRequiredService<AiProctoringJobs>());
    }

    private async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<AiSession> AiRowAsync(FakeAiSession session) =>
        DbAsync(db => db.AiSessions.AsNoTracking().SingleAsync(s => s.SessionId == session.Ids.SessionId, Ct));

    [Fact]
    public async Task AiPreExam_ThenMonitoring_ThenSubmitStopsTheAi()
    {
        using var on = factory.AiProctoring.TurnOn();
        var ai = await SeedAiExamAsync();
        var fake = factory.AiProctoring;

        // The camera check is required, needs consent and a registered card, and the one-photo check is refused.
        var item = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{ai.Exam.Id}", ai.Token))).RootElement;
        Assert.True(item.GetProperty("requiresIdentityVerification").GetBoolean());
        Assert.True(item.GetProperty("liveIdentityCheck").GetBoolean());
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.Conflict, ErrorCodes.ConsentRequired)) { }
        using (await AssertProblemAsync(await StartAsync(ai.Exam.Id, ai.Token), HttpStatusCode.Conflict, ErrorCodes.IdentityVerificationRequired)) { }
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.Conflict, ErrorCodes.FaceNotRegistered)) { }
        var card = TestImages.Face();
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, card)).StatusCode);
        using (await AssertProblemAsync(await PhotoAsync($"/api/exams/{ai.Exam.Id}/identity-verification", ai.Token, TestImages.Face()),
            HttpStatusCode.Conflict, ErrorCodes.PreExamRequired)) { }
        Assert.Empty(fake.Sessions);
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.Forbidden, ErrorCodes.WebClientRequired)) { }

        // The browser gets the address, the path and its one-session token, and nothing else.
        var started = await Web(HttpMethod.Post, ai.PreExam, ai.Token);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.True(started.Headers.CacheControl?.NoStore);
        var connection = (await JsonAsync(started)).RootElement;
        var preExam = fake.Latest(AiSessionKind.PreExam);
        Assert.Equal(["aiServerUrl", "clientToken", "websocketPath"], connection.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("ws://ai-1.test", connection.GetProperty("aiServerUrl").GetString());
        Assert.Equal($"/ws/pre-exam/{preExam.Ids.SessionId}", connection.GetProperty("websocketPath").GetString());
        Assert.Equal(preExam.Token, connection.GetProperty("clientToken").GetString());
        Assert.Equal((AiIds.For(ai.Student.Id), AiIds.For(ai.Exam.Id)), (preExam.Ids.StudentId, preExam.Ids.ExamId));
        Assert.Equal(card, preExam.Reference);
        // Stored protected only.
        Assert.DoesNotContain(preExam.Token, (await AiRowAsync(preExam)).ClientTokenProtected);

        // A reload reconnects to the same session; not verified yet.
        Assert.Equal(preExam.Token, (await JsonAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token))).RootElement.GetProperty("clientToken").GetString());
        Assert.Single(fake.Sessions);
        var status = (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement;
        Assert.Equal("active", status.GetProperty("status").GetString());
        Assert.False(status.GetProperty("verified").GetBoolean());
        using (await AssertProblemAsync(await StartAsync(ai.Exam.Id, ai.Token), HttpStatusCode.Conflict, ErrorCodes.IdentityVerificationRequired)) { }

        // The AI finished: the webhook is enough, and the browser's status request reads the same result.
        preExam.Final = preExam.PreExamFinal(passed: true);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("pre_exam.completed", preExam.Final)).StatusCode);
        status = (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement;
        Assert.Equal("passed", status.GetProperty("status").GetString());
        Assert.True(status.GetProperty("verified").GetBoolean());
        Assert.Equal(1, await DbAsync(db => db.IdentityVerifications.CountAsync(v => v.ExamId == ai.Exam.Id && v.Verified, Ct)));

        // The attempt starts; monitoring runs on the same instance with the passed pre-exam session.
        var attempt = (await JsonAsync(await StartAsync(ai.Exam.Id, ai.Token))).RootElement;
        Assert.True(attempt.GetProperty("aiMonitoring").GetBoolean());
        var attemptId = attempt.GetProperty("id").GetGuid();
        var monitoringPath = $"/api/attempts/{attemptId}/monitoring";
        var camera = (await JsonAsync(await Web(HttpMethod.Post, monitoringPath, ai.Token))).RootElement;
        var monitoring = fake.Latest(AiSessionKind.Monitoring);
        Assert.Equal($"/ws/exam-monitoring/{monitoring.Ids.SessionId}", camera.GetProperty("websocketPath").GetString());
        Assert.Equal(preExam.InstanceUrl, monitoring.InstanceUrl);
        Assert.Equal(preExam.Ids.SessionId, monitoring.PreExamSessionId);
        Assert.Equal(new AiMonitoringOptions(true, true, true, null), monitoring.Options);
        Assert.Equal(monitoring.Token, (await JsonAsync(await Web(HttpMethod.Post, monitoringPath, ai.Token))).RootElement.GetProperty("clientToken").GetString());
        // Only the attempt's own student.
        var other = (await WebLoginAsync(await _api.CreateUserAsync(RoleNames.Student))).AccessToken;
        using (await AssertProblemAsync(await Web(HttpMethod.Post, monitoringPath, other), HttpStatusCode.NotFound, ErrorCodes.AttemptNotFound)) { }
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, other), HttpStatusCode.NotFound, ErrorCodes.ExamNotFound)) { }

        // Submitting stops the AI (once), and the stored session keeps the final result but not the token.
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", ai.Token)).StatusCode);
        await JobAsync(jobs => jobs.RunStopsAsync(Ct));
        await JobAsync(jobs => jobs.RunStopsAsync(Ct));
        Assert.Equal([AiSessionStops.ExamSubmitted], monitoring.StopReasons);
        var row = await AiRowAsync(monitoring);
        Assert.Equal(AiSessionStatus.Stopped, row.Status);
        Assert.NotNull(row.FinalResult);
        Assert.Null(row.ClientTokenProtected);
        using (await AssertProblemAsync(await Web(HttpMethod.Post, monitoringPath, ai.Token), HttpStatusCode.Conflict, ErrorCodes.AttemptClosed)) { }
        Assert.False((await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", ai.Token))).RootElement.GetProperty("aiMonitoring").GetBoolean());
    }

    [Fact]
    public async Task AiMonitoring_IsRefusedWithoutAPassedPreExam_AndAnotherStudentsResultNeverPasses()
    {
        var ai = await SeedAiExamAsync();
        // An attempt that started while AI proctoring was off has no pre-exam session.
        var attemptId = (await JsonAsync(await StartAsync(ai.Exam.Id, ai.Token))).RootElement.GetProperty("id").GetGuid();
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/monitoring", ai.Token),
            HttpStatusCode.ServiceUnavailable, ErrorCodes.AiNotConfigured)) { }

        using var on = factory.AiProctoring.TurnOn();
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/monitoring", ai.Token),
            HttpStatusCode.Conflict, ErrorCodes.PreExamRequired)) { }

        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
        var preExam = factory.AiProctoring.Latest(AiSessionKind.PreExam);
        // A webhook naming another student is ignored; a result that says so is never a pass.
        var forged = preExam.PreExamFinal(passed: true);
        forged["student_id"] = AiIds.For(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("pre_exam.completed", forged)).StatusCode);
        Assert.Equal(AiSessionStatus.Active, (await AiRowAsync(preExam)).Status);
        preExam.Final = forged;
        var status = (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement;
        Assert.Equal("failed", status.GetProperty("status").GetString());
        Assert.False(status.GetProperty("verified").GetBoolean());
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/monitoring", ai.Token),
            HttpStatusCode.Conflict, ErrorCodes.PreExamRequired)) { }
        Assert.DoesNotContain(factory.AiProctoring.Sessions.Values, s => s.Kind == AiSessionKind.Monitoring && s.Ids.StudentId == AiIds.For(ai.Student.Id));
    }

    [Fact]
    public async Task AiWebhook_NeedsAValidSignature_AndADuplicateDeliveryIsIgnored()
    {
        var off = await RawWebhookAsync("{}"u8.ToArray(), AiWebhookSignature.Compute("{}"u8, ApiFactory.AiWebhookSecret));
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);

        using var on = factory.AiProctoring.TurnOn();
        var (ai, attemptId, monitoring) = await StartMonitoredAttemptAsync();
        var violation = monitoring.Violation("v0001");

        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync("violation", violation, signature: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync("violation", violation, signature: "sha256=" + new string('0', 64))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync("violation", violation,
            signature: AiWebhookSignature.Compute("another body"u8, ApiFactory.AiWebhookSecret))).StatusCode);
        Assert.Equal(0, await DbAsync(db => db.ProctoringEvents.CountAsync(e => e.AttemptId == attemptId, Ct)));

        // The same delivery twice, then the same violation in a new delivery: one warning.
        var delivery = Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", violation, delivery)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", violation, delivery)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", violation)).StatusCode);
        var stored = await DbAsync(db => db.ProctoringEvents.AsNoTracking().SingleAsync(e => e.AttemptId == attemptId, Ct));
        Assert.Equal(ProctoringEventType.PhoneDetected, stored.EventType);
        Assert.Equal(("v0001", 1, 0.87m), (stored.AiViolationId, stored.AiWarningNumber, stored.Confidence));
        Assert.True(stored.CountedAsWarning);
        // The AI's local time without a zone is not trusted.
        Assert.Null(stored.ClientOccurredAt);
        Assert.Equal(1, (await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", ai.Token))).RootElement.GetProperty("warningCount").GetInt32());

        // Unknown sessions and events are answered 200 and ignored; a body outside the contract is 400.
        var stranger = new FakeAiSession(FakeAiProctoringClient.First, new AiSessionIds("s", "e", "mon-unknown"), AiSessionKind.Monitoring);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", stranger.Violation("v0001"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("something.new", violation)).StatusCode);
        foreach (var bad in new[] { "not json", "[]", """{"event":"violation","data":{}}""", """{"event":"violation","delivery_id":"a b","data":{}}""" })
        {
            var bytes = Encoding.UTF8.GetBytes(bad);
            Assert.Equal(HttpStatusCode.BadRequest, (await RawWebhookAsync(bytes, AiWebhookSignature.Compute(bytes, ApiFactory.AiWebhookSecret))).StatusCode);
        }
        var tooLarge = new byte[2 * 1024 * 1024 + 1];
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await RawWebhookAsync(tooLarge, AiWebhookSignature.Compute(tooLarge, ApiFactory.AiWebhookSecret))).StatusCode);
        Assert.Equal(1, await DbAsync(db => db.ProctoringEvents.CountAsync(e => e.AttemptId == attemptId, Ct)));
    }

    [Fact]
    public async Task AiWarnings_TerminateAtTheExamsLimit_Once_AndStopTheAi()
    {
        using var on = factory.AiProctoring.TurnOn();
        var (ai, attemptId, monitoring) = await StartMonitoredAttemptAsync(warningLimit: 2);

        var first = monitoring.Violation("v0001", "eye_tracking");
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", first)).StatusCode);
        Assert.Equal(AttemptStatus.InProgress, (await DbAsync(db => db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct))).Status);

        var second = monitoring.Violation("v0002", "face_mismatch");
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", second)).StatusCode);
        // Late and repeated events after the limit change nothing about the attempt.
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", second)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", monitoring.Violation("v0003", "face_missing"))).StatusCode);

        var attempt = await DbAsync(db => db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct));
        Assert.Equal((AttemptStatus.Terminated, 2), (attempt.Status, attempt.WarningCount));
        var events = await DbAsync(db => db.ProctoringEvents.AsNoTracking().Where(e => e.AttemptId == attemptId).OrderBy(e => e.AiViolationId).ToListAsync(Ct));
        Assert.Equal([true, true, false], events.Select(e => e.CountedAsWarning));
        Assert.Equal([ProctoringEventType.LookingAway, ProctoringEventType.IdentityMismatch, ProctoringEventType.NoFaceDetected], events.Select(e => e.EventType));
        Assert.Single(await AlertsAsync(attemptId));

        await JobAsync(jobs => jobs.RunStopsAsync(Ct));
        Assert.Equal([AiSessionStops.WarningLimitReached], monitoring.StopReasons);
        // The AI's own events after the stop change nothing either.
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("session.stopped", monitoring.MonitoringFinal("stopped"))).StatusCode);
        Assert.Equal(AiSessionStatus.Stopped, (await AiRowAsync(monitoring)).Status);
        Assert.Equal(3, await DbAsync(db => db.ProctoringEvents.CountAsync(e => e.AttemptId == attemptId, Ct)));
        Assert.Equal(2, (await DbAsync(db => db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct))).WarningCount);

        // The browser cannot report the AI's own warning types.
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", ai.Token, new { type = "IdentityMismatch" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
    }

    [Fact]
    public async Task AiTermination_TerminatesTheAttempt_AndMissedWarningsAreInTheFinalResult()
    {
        using var on = factory.AiProctoring.TurnOn();
        var (_, attemptId, monitoring) = await StartMonitoredAttemptAsync();
        // Neither warning arrived by itself: the AI's termination carries both.
        monitoring.Violation("v0001", "multiple_faces");
        monitoring.Violation("v0002", "exam_terminated");
        var final = monitoring.MonitoringFinal("terminated");
        monitoring.Final = final;
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("exam.terminated", final)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("session.stopped", final)).StatusCode);

        Assert.Equal(AiSessionStatus.Terminated, (await AiRowAsync(monitoring)).Status);
        Assert.Equal(AttemptStatus.Terminated, (await DbAsync(db => db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct))).Status);
        Assert.Equal(2, await DbAsync(db => db.ProctoringEvents.CountAsync(e => e.AttemptId == attemptId, Ct)));
        await JobAsync(jobs => jobs.RunStopsAsync(Ct));
        Assert.Empty(monitoring.StopReasons);
    }

    [Fact]
    public async Task AiEvidence_IsCopiedEncrypted_TheVideoIsRetried_AndOnlyTheExamsInstructorSeesIt()
    {
        using var on = factory.AiProctoring.TurnOn();
        var (ai, attemptId, monitoring) = await StartMonitoredAttemptAsync();
        byte[] jpeg = [0xFF, 0xD8, .. Encoding.ASCII.GetBytes("SCREENSHOT-BYTES"), 0xFF, 0xD9];
        byte[] mp4 = [.. Encoding.ASCII.GetBytes("....ftypVIDEO-BYTES")];
        var key = $"{monitoring.Ids.SessionId}/v0001/";
        factory.AiProctoring.Evidence[key + "Screenshot"] = new([new AiEvidenceDownload(AiEvidenceOutcome.Saved, jpeg, "image/jpeg")]);
        // 409 video_not_ready twice, then the clip.
        factory.AiProctoring.Evidence[key + "Video"] = new([
            new AiEvidenceDownload(AiEvidenceOutcome.NotReady, null, null), new AiEvidenceDownload(AiEvidenceOutcome.NotReady, null, null),
            new AiEvidenceDownload(AiEvidenceOutcome.Saved, mp4, "video/mp4")]);
        // A clip that is never written.
        factory.AiProctoring.Evidence[$"{monitoring.Ids.SessionId}/v0002/Video"] = new([new AiEvidenceDownload(AiEvidenceOutcome.NotReady, null, null)]);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", monitoring.Violation("v0001"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("violation", monitoring.Violation("v0002", screenshot: false))).StatusCode);
        var incidentId = await DbAsync(db => db.ProctoringEvents.Where(e => e.AiViolationId == "v0001" && e.AttemptId == attemptId).Select(e => e.Id).SingleAsync(Ct));

        async Task<Dictionary<string, AiEvidenceFile>> FilesAsync() => await DbAsync(db => db.AiEvidenceFiles.AsNoTracking()
            .Where(f => f.AiSessionId == db.AiSessions.Single(s => s.SessionId == monitoring.Ids.SessionId).Id)
            .ToDictionaryAsync(f => $"{f.ViolationId}/{f.Kind}", Ct));

        var from = DateTimeOffset.UtcNow;
        await JobAsync(jobs => jobs.RunEvidenceAsync(Ct));
        Assert.Equal(AiEvidenceStatus.Saved, (await FilesAsync())["v0001/Screenshot"].Status);
        Assert.Equal(AiEvidenceStatus.Pending, (await FilesAsync())["v0001/Video"].Status);
        for (var seconds = 6; seconds <= 18; seconds += 6)
        {
            using (factory.Clock.FreezeAt(from.AddSeconds(seconds)))
                await JobAsync(jobs => jobs.RunEvidenceAsync(Ct));
        }
        var files = await FilesAsync();
        Assert.Equal((AiEvidenceStatus.Saved, 3), (files["v0001/Video"].Status, files["v0001/Video"].Tries));
        Assert.Equal(mp4.Length, files["v0001/Video"].SizeBytes);
        Assert.Equal(AiEvidenceStatus.Pending, files["v0002/Video"].Status);
        for (var seconds = 24; seconds <= 140; seconds += 6)
        {
            using (factory.Clock.FreezeAt(from.AddSeconds(seconds)))
                await JobAsync(jobs => jobs.RunEvidenceAsync(Ct));
        }
        files = await FilesAsync();
        Assert.Equal(AiEvidenceStatus.Failed, files["v0002/Video"].Status);
        Assert.NotNull(files["v0002/Video"].LastError);

        // On disk the files are encrypted.
        foreach (var file in files.Values.Where(f => f.StorageKey is not null))
        {
            var path = Directory.EnumerateFiles(Path.Combine(ApiFactory.PrivateStorageRoot, "documents"), "*", SearchOption.AllDirectories)
                .Single(p => Path.GetFileName(p).StartsWith(file.StorageKey!, StringComparison.OrdinalIgnoreCase));
            var content = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path, Ct));
            Assert.DoesNotContain("SCREENSHOT-BYTES", content);
            Assert.DoesNotContain("VIDEO-BYTES", content);
        }

        // The exam's instructor sees the state in the incident and downloads the files; nobody else can.
        var instructor = (await _api.LoginAsync(ai.Instructor)).AccessToken;
        var incident = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/incidents/{incidentId}", instructor))).RootElement;
        Assert.Equal("v0001", incident.GetProperty("aiViolationId").GetString());
        Assert.Equal(["Screenshot:Saved", "Video:Saved"], incident.GetProperty("evidence").EnumerateArray()
            .Select(e => $"{e.GetProperty("kind").GetString()}:{e.GetProperty("status").GetString()}").Order());
        var screenshot = await SendAsync(HttpMethod.Get, $"/api/incidents/{incidentId}/evidence/screenshot", instructor);
        Assert.Equal(HttpStatusCode.OK, screenshot.StatusCode);
        Assert.Equal("image/jpeg", screenshot.Content.Headers.ContentType?.MediaType);
        Assert.True(screenshot.Headers.CacheControl?.NoStore);
        Assert.Equal(jpeg, await screenshot.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(mp4, await (await SendAsync(HttpMethod.Get, $"/api/incidents/{incidentId}/evidence/video", instructor)).Content.ReadAsByteArrayAsync(Ct));
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/incidents/{incidentId}/evidence/log", instructor), HttpStatusCode.NotFound, ErrorCodes.EvidenceNotFound)) { }
        var stranger = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/incidents/{incidentId}/evidence/video", stranger), HttpStatusCode.NotFound, ErrorCodes.IncidentNotFound)) { }
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"/api/incidents/{incidentId}/evidence/video", ai.Token)).StatusCode);
        Assert.True(await DbAsync(db => db.AuditLog.AnyAsync(e => e.Action == "proctoring.view_ai_evidence" && e.TargetId == incidentId.ToString(), Ct)));

        // Staff also list the exam's AI sessions.
        var sessions = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/exams/{ai.Exam.Id}/ai-sessions", instructor))).RootElement.GetProperty("items");
        Assert.Equal(["Monitoring:2", "PreExam:0"], sessions.EnumerateArray().Select(s => $"{s.GetProperty("kind").GetString()}:{s.GetProperty("warnings").GetInt32()}").Order());
        Assert.DoesNotContain("oken", sessions.GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{ai.Exam.Id}/ai-sessions", stranger)).StatusCode);
    }

    [Fact]
    public async Task Reconciliation_FindsMissedWarnings_AndALostSessionAlertsTheInstructor()
    {
        using var on = factory.AiProctoring.TurnOn();
        var (ai, attemptId, monitoring) = await StartMonitoredAttemptAsync();
        monitoring.Violation("v0001");

        // Nothing is due in the first minute; then the active session is read and the missed warning stored.
        await JobAsync(jobs => jobs.ReconcileAsync(Ct));
        Assert.Equal(0, await DbAsync(db => db.ProctoringEvents.CountAsync(e => e.AttemptId == attemptId, Ct)));
        using (factory.Clock.Advance(TimeSpan.FromSeconds(61)))
            await JobAsync(jobs => jobs.ReconcileAsync(Ct));
        Assert.Equal(1, await DbAsync(db => db.ProctoringEvents.CountAsync(e => e.AttemptId == attemptId && e.AiViolationId == "v0001", Ct)));

        // The service cannot be reached: nothing changes. It restarted and forgot the session (404): lost, once.
        factory.AiProctoring.Down = true;
        using (factory.Clock.Advance(TimeSpan.FromSeconds(125)))
            await JobAsync(jobs => jobs.ReconcileAsync(Ct));
        Assert.Equal(AiSessionStatus.Active, (await AiRowAsync(monitoring)).Status);
        factory.AiProctoring.Down = false;
        factory.AiProctoring.Sessions.Remove(monitoring.Ids.SessionId);
        for (var minutes = 4; minutes <= 6; minutes++)
        {
            using (factory.Clock.Advance(TimeSpan.FromMinutes(minutes)))
                await JobAsync(jobs => jobs.ReconcileAsync(Ct));
        }
        Assert.Equal(AiSessionStatus.Lost, (await AiRowAsync(monitoring)).Status);
        Assert.Equal(1, await DbAsync(db => db.ProctoringEvents.CountAsync(e => e.AttemptId == attemptId && e.EventType == ProctoringEventType.CameraOrMicLost, Ct)));
        Assert.Equal(1, await DbAsync(db => db.Notifications.CountAsync(n => n.AttemptId == attemptId && n.Type == NotificationTypes.AiMonitoringLost && n.UserId == ai.Instructor.Id, Ct)));
        // The attempt goes on: the instructor decides.
        Assert.Equal(AttemptStatus.InProgress, (await DbAsync(db => db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct))).Status);
    }

    [Fact]
    public async Task AiMonitoring_StopsWhenTheTimeIsUp()
    {
        using var on = factory.AiProctoring.TurnOn();
        var (ai, attemptId, monitoring) = await StartMonitoredAttemptAsync();
        using (factory.Clock.FreezeAt(ai.Exam.EndsAt.AddMinutes(2)))
        {
            await using (var scope = factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<ExamProctoring.Application.Attempts.AttemptService>().CloseExpiredAttemptsAsync(Ct);
            await JobAsync(jobs => jobs.RunStopsAsync(Ct));
        }
        Assert.Equal([AiSessionStops.TimeUp], monitoring.StopReasons);
        Assert.Equal(AiSessionStatus.Stopped, (await AiRowAsync(monitoring)).Status);
        Assert.Equal(AttemptStatus.AutoSubmitted, (await DbAsync(db => db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct))).Status);
    }

    [Fact]
    public async Task BlockedPreExam_NeedsAnInstructorsReset()
    {
        using var on = factory.AiProctoring.TurnOn();
        var ai = await SeedAiExamAsync();
        var fake = factory.AiProctoring;
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face())).StatusCode);
        await ConsentAsync(ai);
        await Web(HttpMethod.Post, ai.PreExam, ai.Token);
        var first = fake.Latest(AiSessionKind.PreExam);
        var instructor = (await _api.LoginAsync(ai.Instructor)).AccessToken;
        var reset = $"/api/exams/{ai.Exam.Id}/students/{ai.Student.Id}/pre-exam/reset";

        // A student who still has attempts has nothing to reset.
        first.FailOne();
        first.FailOne();
        Assert.Equal(("active", 2, 3), await PreExamAsync(ai));
        Assert.False((await JsonAsync(await SendAsync(HttpMethod.Post, reset, instructor))).RootElement.GetProperty("reset").GetBoolean());

        // The third one ends the AI session: no new session until the reset, and the webhook changes nothing any more.
        first.FailOne();
        Assert.Equal(("blocked", 3, 3), await PreExamAsync(ai));
        Assert.Equal([PreExamAttempts.StopReason], first.StopReasons);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("pre_exam.completed", first.Final!)).StatusCode);
        Assert.Equal(("blocked", 3, 3), await PreExamAsync(ai));
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.Conflict, ErrorCodes.PreExamBlocked)) { }
        var stranger = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, reset, stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, reset, ai.Token)).StatusCode);
        Assert.True((await JsonAsync(await SendAsync(HttpMethod.Post, reset, instructor))).RootElement.GetProperty("reset").GetBoolean());
        Assert.False((await JsonAsync(await SendAsync(HttpMethod.Post, reset, instructor))).RootElement.GetProperty("reset").GetBoolean());
        Assert.Equal(1, await DbAsync(db => db.AuditLog.CountAsync(e => e.Action == "proctoring.reset_pre_exam" && e.TargetId == first.Ids.SessionId, Ct)));
        Assert.Equal(("failed", 0, 3), await PreExamAsync(ai));

        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
        var second = fake.Latest(AiSessionKind.PreExam);
        Assert.NotEqual(first.Ids.SessionId, second.Ids.SessionId);

        // One failed attempt is not a block: the student starts again without help.
        second.Final = second.PreExamFinal(passed: false, attempts: 1);
        Assert.Equal("failed", (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
        Assert.Equal(3, fake.Sessions.Count);
        Assert.Equal(0, first.Resets);
    }

    private async Task<(string? Status, int Attempts, int MaxAttempts)> PreExamAsync(AiExam ai)
    {
        var status = (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement;
        return (status.GetProperty("status").GetString(), status.GetProperty("attempts").GetInt32(), status.GetProperty("maxAttempts").GetInt32());
    }

    // A student at the camera check.
    private async Task<(AiExam Exam, FakeAiSession Session)> StartPreExamAsync()
    {
        var ai = await SeedAiExamAsync();
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face())).StatusCode);
        await ConsentAsync(ai);
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
        return (ai, factory.AiProctoring.Latest(AiSessionKind.PreExam));
    }

    // The Admin's setting. Dispose puts the default back: the setting is the whole site's.
    private async Task<IAsyncDisposable> AttemptLimitAsync(int attempts)
    {
        var admin = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Admin))).AccessToken;
        Task SetAsync(int value) => SendAsync(HttpMethod.Put, "/api/admin/settings", admin, new { faceVerificationMaxAttempts = value });
        await SetAsync(attempts);
        return new OnDispose(() => SetAsync(3));
    }

    private sealed class OnDispose(Func<Task> run) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await run();
    }

    [Fact]
    public async Task AResultThatArrivesTwiceAtOnce_IsStoredOnce_AndTheStudentSeesIt()
    {
        using var on = factory.AiProctoring.TurnOn();
        var (ai, session) = await StartPreExamAsync();
        session.Final = session.PreExamFinal(passed: true);
        var pages = Enumerable.Range(0, 4).Select(_ => Web(HttpMethod.Get, ai.PreExam, ai.Token)).ToList();
        var webhook = WebhookAsync("pre_exam.completed", session.Final);
        foreach (var answer in await Task.WhenAll(pages))
        {
            var status = (await JsonAsync(answer)).RootElement;
            Assert.Equal(("passed", true), (status.GetProperty("status").GetString(), status.GetProperty("verified").GetBoolean()));
        }
        Assert.Equal(HttpStatusCode.OK, (await webhook).StatusCode);
        Assert.Equal(1, await DbAsync(db => db.IdentityVerifications.CountAsync(v => v.StudentId == ai.Student.Id, Ct)));
    }

    [Fact]
    public async Task AFewerAttemptsSetting_StopsTheAi_AndALatePassDoesNotCount()
    {
        using var on = factory.AiProctoring.TurnOn();
        await using var limit = await AttemptLimitAsync(2);
        var (ai, session) = await StartPreExamAsync();

        session.FailOne();
        Assert.Equal(("active", 1, 2), await PreExamAsync(ai));
        session.FailOne();
        Assert.Equal(("blocked", 2, 2), await PreExamAsync(ai));
        Assert.Equal([PreExamAttempts.StopReason], session.StopReasons);
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.Conflict, ErrorCodes.PreExamBlocked)) { }

        // A page that never asks the backend: the AI passes the student on attempt 3 of 2, and the backend refuses it.
        var (late, lateSession) = await StartPreExamAsync();
        lateSession.Final = lateSession.PreExamFinal(passed: true, attempts: 3);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("pre_exam.completed", lateSession.Final)).StatusCode);
        Assert.Equal(("blocked", 3, 2), await PreExamAsync(late));
        Assert.False((await JsonAsync(await Web(HttpMethod.Get, late.PreExam, late.Token))).RootElement.GetProperty("verified").GetBoolean());
        Assert.False(await DbAsync(db => db.IdentityVerifications.AnyAsync(v => v.StudentId == late.Student.Id && v.Verified, Ct)));

        // The background job applies the limit too.
        var (left, leftSession) = await StartPreExamAsync();
        leftSession.FailOne();
        leftSession.FailOne();
        await JobAsync(async jobs => await jobs.ReconcileOneAsync(await AiRowAsync(leftSession), Ct));
        Assert.Equal(AiSessionStatus.Blocked, (await AiRowAsync(leftSession)).Status);
        Assert.Equal(("blocked", 2, 2), await PreExamAsync(left));
    }

    [Fact]
    public async Task AMoreAttemptsSetting_LetsTheAiGoOn_AndCountsThemAll()
    {
        using var on = factory.AiProctoring.TurnOn();
        await using var limit = await AttemptLimitAsync(5);
        var (ai, session) = await StartPreExamAsync();

        session.FailOne();
        session.FailOne();
        session.FailOne();
        Assert.Equal("blocked", session.LastStatus);
        Assert.Equal(("active", 3, 5), await PreExamAsync(ai));
        Assert.Equal(1, session.Resets);

        // Until the next frame the AI service still says "blocked, attempt 3": not counted again.
        Assert.Equal("blocked", session.LastStatus);
        Assert.Equal(("active", 3, 5), await PreExamAsync(ai));
        Assert.Equal((1, 3), (session.Resets, (await AiRowAsync(session)).AttemptsBeforeReset));

        session.Frame();
        Assert.Equal(("active", 3, 5), await PreExamAsync(ai));
        session.FailOne();
        Assert.Equal(("active", 4, 5), await PreExamAsync(ai));
        session.FailOne();
        Assert.Equal(("blocked", 5, 5), await PreExamAsync(ai));
        Assert.Equal((1, 5), (session.Resets, (await AiRowAsync(session)).Attempts));

        // The Admin raises the limit: the student goes on with the attempts that are left, without an instructor.
        await using (await AttemptLimitAsync(6))
        {
            Assert.Equal(("failed", 5, 6), await PreExamAsync(ai));
            Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
            var second = factory.AiProctoring.Latest(AiSessionKind.PreExam);
            Assert.NotEqual(session.Ids.SessionId, second.Ids.SessionId);
            second.Final = second.PreExamFinal(passed: true, attempts: 1);
            var passed = (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement;
            Assert.Equal(("passed", true), (passed.GetProperty("status").GetString(), passed.GetProperty("verified").GetBoolean()));
        }
    }

    [Fact]
    public async Task AMultipleOfThree_BlocksAfterTheAisOwnBlock()
    {
        using var on = factory.AiProctoring.TurnOn();
        await using var limit = await AttemptLimitAsync(6);
        var (ai, session) = await StartPreExamAsync();
        for (var i = 0; i < 3; i++)
            session.FailOne();
        Assert.Equal(("active", 3, 6), await PreExamAsync(ai));
        for (var i = 0; i < 3; i++)
            session.FailOne();
        Assert.Equal(("blocked", 6, 6), await PreExamAsync(ai));
        Assert.Equal(6, (await AiRowAsync(session)).Attempts);
    }

    [Fact]
    public async Task OpeningThePageAgain_DoesNotGiveNewAttempts()
    {
        using var on = factory.AiProctoring.TurnOn();
        await using var limit = await AttemptLimitAsync(3);
        var (ai, first) = await StartPreExamAsync();
        first.FailOne();
        first.FailOne();
        // The student left: the AI service ends the session by itself after a while.
        first.Final = first.PreExamFinal(passed: false, attempts: first.Checks);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync("pre_exam.completed", first.Final)).StatusCode);
        Assert.Equal(("failed", 2, 3), await PreExamAsync(ai));

        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
        var second = factory.AiProctoring.Latest(AiSessionKind.PreExam);
        Assert.NotEqual(first.Ids.SessionId, second.Ids.SessionId);
        Assert.Equal(("active", 2, 3), await PreExamAsync(ai));
        second.FailOne();
        Assert.Equal(("blocked", 3, 3), await PreExamAsync(ai));

        // Lowered while a student with failed attempts is away: blocked, and the instructor sees and resets it.
        var (away, awaySession) = await StartPreExamAsync();
        awaySession.FailOne();
        awaySession.Final = awaySession.PreExamFinal(passed: false, attempts: 1);
        Assert.Equal(("failed", 1, 3), await PreExamAsync(away));
        await using (await AttemptLimitAsync(1))
        {
            using (await AssertProblemAsync(await Web(HttpMethod.Post, away.PreExam, away.Token), HttpStatusCode.Conflict, ErrorCodes.PreExamBlocked)) { }
            Assert.Equal(AiSessionStatus.Blocked, (await AiRowAsync(awaySession)).Status);
            var instructor = (await _api.LoginAsync(away.Instructor)).AccessToken;
            var reset = $"/api/exams/{away.Exam.Id}/students/{away.Student.Id}/pre-exam/reset";
            Assert.True((await JsonAsync(await SendAsync(HttpMethod.Post, reset, instructor))).RootElement.GetProperty("reset").GetBoolean());
            Assert.Equal(("failed", 0, 1), await PreExamAsync(away));
            Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, away.PreExam, away.Token)).StatusCode);
        }
    }

    [Fact]
    public async Task ACardPhotoTheAiCannotUse_MayBeUploadedAgain_ButAUsableOneCannotBeSwapped()
    {
        using var on = factory.AiProctoring.TurnOn();
        var ai = await SeedAiExamAsync();
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face())).StatusCode);
        await ConsentAsync(ai);
        await Web(HttpMethod.Post, ai.PreExam, ai.Token);

        // A failed check is not the photo's fault: the registered face stays.
        var first = factory.AiProctoring.Latest(AiSessionKind.PreExam);
        first.Final = first.PreExamFinal(passed: false);
        Assert.Equal("failed", (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement.GetProperty("status").GetString());
        using (await AssertProblemAsync(await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face()), HttpStatusCode.Conflict, ErrorCodes.FaceAlreadyRegistered)) { }

        await Web(HttpMethod.Post, ai.PreExam, ai.Token);
        var second = factory.AiProctoring.Latest(AiSessionKind.PreExam);
        second.Final = second.PreExamFinal(passed: false, attempts: 0);
        second.Final["status"] = "setup_error";
        second.Final["result"]!["reason"] = "setup error: registered photo must contain exactly one face (found 2)";
        Assert.Equal("photo_unusable", (await JsonAsync(await Web(HttpMethod.Get, ai.PreExam, ai.Token))).RootElement.GetProperty("status").GetString());
        Assert.True((await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/face", ai.Token))).RootElement.GetProperty("newPhotoNeeded").GetBoolean());

        // Replaced once; the new photo is the reference from then on and cannot be swapped.
        var better = TestImages.Face();
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, better)).StatusCode);
        Assert.False((await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/face", ai.Token))).RootElement.GetProperty("newPhotoNeeded").GetBoolean());
        using (await AssertProblemAsync(await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face()), HttpStatusCode.Conflict, ErrorCodes.FaceAlreadyRegistered)) { }
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);
        Assert.Equal(better, factory.AiProctoring.Latest(AiSessionKind.PreExam).Reference);
    }

    [Fact]
    public async Task APreExamSession_GoesWithAnUnpublishedExamThatIsDeleted()
    {
        using var on = factory.AiProctoring.TurnOn();
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructor.Id);
        exam.StartsAt = DateTimeOffset.UtcNow.AddMinutes(5);
        await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
        var ai = new AiExam(exam, instructor, student, (await WebLoginAsync(student)).AccessToken);
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face())).StatusCode);
        await ConsentAsync(ai);
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, ai.PreExam, ai.Token)).StatusCode);

        var token = (await _api.LoginAsync(instructor)).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam.Id}/unpublish", token)).StatusCode);
        // A student's consent keeps an exam from being deleted (FK_ProctoringConsents_Exams_ExamId, not part of this
        // change); without it, the pre-exam session goes with the exam.
        await DbAsync(db => db.ProctoringConsents.Where(c => c.ExamId == exam.Id).ExecuteDeleteAsync(Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/exams/{exam.Id}", token)).StatusCode);
        Assert.Equal(0, await DbAsync(db => db.AiSessions.CountAsync(s => s.ExamId == exam.Id, Ct)));
    }

    [Fact]
    public async Task AiInstance_WithTheMostRoomIsUsed_AndFullOrUnreachableIsReported()
    {
        using var on = factory.AiProctoring.TurnOn();
        var fake = factory.AiProctoring;
        var ai = await SeedAiExamAsync();
        Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/identity-card", ai.Token, TestImages.Face())).StatusCode);
        await ConsentAsync(ai);

        fake.Down = true;
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiServiceUnavailable)) { }
        fake.Down = false;
        fake.Health[FakeAiProctoringClient.First] = new AiInstanceHealth(true, 4, 4);
        fake.Health[FakeAiProctoringClient.Second] = new AiInstanceHealth(true, 4, 4);
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiServerFull)) { }
        // Models still loading: not usable yet.
        fake.Health[FakeAiProctoringClient.First] = new AiInstanceHealth(false, 0, 4);
        fake.Health[FakeAiProctoringClient.Second] = null;
        using (await AssertProblemAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiServiceUnavailable)) { }

        // The emptier one fills up between its health check and the request: the other one takes the session.
        fake.Health[FakeAiProctoringClient.First] = new AiInstanceHealth(true, 0, 4);
        fake.Health[FakeAiProctoringClient.Second] = new AiInstanceHealth(true, 2, 4);
        fake.Full.Add(FakeAiProctoringClient.First);
        var connection = (await JsonAsync(await Web(HttpMethod.Post, ai.PreExam, ai.Token))).RootElement;
        Assert.Equal("ws://ai-2.test", connection.GetProperty("aiServerUrl").GetString());
        Assert.Equal(FakeAiProctoringClient.Second, fake.Latest(AiSessionKind.PreExam).InstanceUrl);
    }
}
