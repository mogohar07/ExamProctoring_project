using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ExamProctoring.Application.AiProctoring;
using ExamProctoring.Domain.Proctoring;
using ExamProctoring.Infrastructure.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ExamProctoring.IntegrationTests;

// The HTTP client of the Examora AI service (docs/EXAMORA_AI_INTEGRATION.md §4) with a stub handler (no network): what is
// sent, how each error is read, and that an answer outside the contract is never used.
public sealed class ExamoraAiClientTests
{
    private const string Url = "https://ai-1.test";
    private const string Key = "test-key-not-a-secret";
    private static readonly AiSessionIds Ids = new("student1", "exam1", "pre-0001");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Created(string program, string path, string session = "pre-0001") => $$"""
        {"session_id":"{{session}}","student_id":"student1","exam_id":"exam1","program":"{{program}}","websocket_path":"{{path}}",
         "client_token":"abcdefghijklmnopqrstuvwxyz","token_expires_in":900.0,"recommended_fps":10,"frame_width":640,"frame_height":480}
        """;

    [Fact]
    public async Task PreExam_SendsTheIdsAndTheReferencePhoto_WithTheKeyHeader()
    {
        var stub = new Stub(_ => Json(200, Created("pre_exam", "/ws/pre-exam/pre-0001")));
        var session = await Client(stub).CreatePreExamAsync(Url, Ids, [1, 2, 3], Ct);

        Assert.Equal(("pre-0001", "/ws/pre-exam/pre-0001", "abcdefghijklmnopqrstuvwxyz", 900),
            (session.SessionId, session.WebsocketPath, session.ClientToken, session.TokenExpiresInSeconds));
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, "https://ai-1.test/pre-exam", Key), (request.Method, request.Uri, request.Key));
        Assert.Equal("""{"student_id":"student1","exam_id":"exam1","session_id":"pre-0001","reference_image":"AQID"}""", request.Body);
    }

    [Fact]
    public async Task Monitoring_SendsThePreExamSessionAndTheOptions_WithoutThePhoto()
    {
        var stub = new Stub(_ => Json(200, Created("exam_monitoring", "/ws/exam-monitoring/mon-0001", "mon-0001")));
        await Client(stub).CreateMonitoringAsync(Url, Ids with { SessionId = "mon-0001" }, "pre-0001", new AiMonitoringOptions(true, false, true, null), Ct);
        var json = JsonNode.Parse(Assert.Single(stub.Requests).Body)!;
        Assert.Equal("pre-0001", json["pre_exam_session_id"]!.GetValue<string>());
        Assert.False(json["options"]!["eye_tracking"]!.GetValue<bool>());
        Assert.Null(json["options"]!["test_mode_interval"]);
        Assert.Null(json["reference_image"]);
    }

    [Fact]
    public async Task Health_NeedsNoKey_AndAnUnusableAnswerIsNull()
    {
        var stub = new Stub(_ => Json(200, """{"status":"ok","models_ready":true,"active_sessions":1,"max_sessions":4}"""));
        Assert.Equal(new AiInstanceHealth(true, 1, 4), await Client(stub).HealthAsync(Url, Ct));
        Assert.Null(Assert.Single(stub.Requests).Key);

        Assert.Null(await Client(new Stub(_ => Json(200, """{"status":"ok"}"""))).HealthAsync(Url, Ct));
        Assert.Null(await Client(new Stub(_ => Json(500, "{}"))).HealthAsync(Url, Ct));
        Assert.Null(await Client(new Stub(_ => Json(200, "<html>"))).HealthAsync(Url, Ct));
        Assert.Null(await Client(new Stub(_ => throw new HttpRequestException("refused"))).HealthAsync(Url, Ct));
    }

    [Theory]
    [InlineData(409, """{"status":"error","error":"session_exists","message":"x"}""", 409, AiErrorCodes.SessionExists, false)]
    [InlineData(503, """{"status":"error","error":"server_full","message":"x"}""", 503, AiErrorCodes.ServerFull, false)]
    [InlineData(403, """{"status":"error","error":"pre_exam_not_passed","message":"x"}""", 403, AiErrorCodes.PreExamNotPassed, false)]
    [InlineData(422, """{"status":"error","error":"reference_image_required","message":"x"}""", 422, AiErrorCodes.ReferenceImageRequired, false)]
    [InlineData(422, """{"detail":[{"loc":["body"],"msg":"field required"}]}""", 422, "error", false)]
    [InlineData(401, """{"detail":"missing or wrong X-API-Key"}""", 401, AiErrorCodes.Unauthorized, false)]
    [InlineData(500, "Internal Server Error", 500, "error", true)]
    public async Task Errors_KeepTheServicesStatusAndCode(int status, string body, int expectedStatus, string code, bool unavailable)
    {
        var failure = await Assert.ThrowsAsync<AiServiceException>(() =>
            Client(new Stub(_ => Json(status, body))).CreatePreExamAsync(Url, Ids, [1], Ct));
        Assert.Equal((expectedStatus, code, unavailable), (failure.Status, failure.Code, failure.IsUnavailable));
        Assert.DoesNotContain(Key, failure.Message);
    }

    [Fact]
    public async Task ProctorReset_TellsWhetherTheSessionWasBlocked()
    {
        foreach (var reset in new[] { true, false })
        {
            var stub = new Stub(_ => Json(200, $$"""{"session_id":"pre-0001","reset":{{(reset ? "true" : "false")}}}"""));
            Assert.Equal(reset, await Client(stub).ProctorResetAsync(Url, "pre-0001", Ct));
            var request = Assert.Single(stub.Requests);
            Assert.Equal((HttpMethod.Post, "https://ai-1.test/pre-exam/pre-0001/proctor-reset", Key), (request.Method, request.Uri, request.Key));
        }
        await Assert.ThrowsAsync<AiServiceException>(() => Client(new Stub(_ => Json(200, """{"session_id":"pre-0001"}"""))).ProctorResetAsync(Url, "pre-0001", Ct));
    }

    [Fact]
    public async Task TimeoutsAndConnectionErrors_AreUnavailable()
    {
        var refused = await Assert.ThrowsAsync<AiServiceException>(() =>
            Client(new Stub(_ => throw new HttpRequestException("refused"))).GetSessionAsync(Url, "pre-0001", Ct));
        Assert.Equal((0, AiErrorCodes.Unavailable, true), (refused.Status, refused.Code, refused.IsUnavailable));

        var slow = new Stub(_ => Json(200, "{}")) { Delay = TimeSpan.FromSeconds(30) };
        var timeout = await Assert.ThrowsAsync<AiServiceException>(() => Client(slow, timeoutSeconds: 1).GetSessionAsync(Url, "pre-0001", Ct));
        Assert.Equal((0, AiErrorCodes.Unavailable), (timeout.Status, timeout.Code));

        // The caller giving up is not an AI failure.
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        gone.CancelAfter(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(slow).GetSessionAsync(Url, "pre-0001", gone.Token));
    }

    [Fact]
    public async Task AnswersOutsideTheContract_AreNeverUsed()
    {
        // Another session's token, another path, no token, or no JSON object.
        foreach (var body in new[]
        {
            Created("pre_exam", "/ws/pre-exam/pre-0002", "pre-0002"),
            Created("pre_exam", "/ws/exam-monitoring/pre-0001"),
            """{"session_id":"pre-0001","student_id":"student1","exam_id":"exam1","websocket_path":"/ws/pre-exam/pre-0001"}""",
            "[]", "not json",
        })
        {
            var failure = await Assert.ThrowsAsync<AiServiceException>(() => Client(new Stub(_ => Json(200, body))).CreatePreExamAsync(Url, Ids, [1], Ct));
            Assert.Equal(0, failure.Status);
        }

        Assert.Equal(0, (await Assert.ThrowsAsync<AiServiceException>(() =>
            Client(new Stub(_ => Json(200, """{"session_id":"other","violations":[]}"""))).ViolationsAsync(Url, "mon-0001", Ct))).Status);

        // An id that would change the path is refused before any call.
        var stub = new Stub(_ => Json(200, "{}"));
        await Assert.ThrowsAsync<AiServiceException>(() => Client(stub).DownloadEvidenceAsync(Url, "mon-0001", "../../x", AiEvidenceKind.Video, Ct));
        await Assert.ThrowsAsync<AiServiceException>(() => Client(stub).GetSessionAsync(Url, "..", Ct));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task SessionStatus_Stop_AndViolations_AreRead()
    {
        var active = await Client(new Stub(_ => Json(200, """
            {"session_id":"pre-0001","student_id":"student1","exam_id":"exam1","program":"pre_exam","state":"active","connected":true,
             "frames_processed":10,"frames_dropped":0,"warnings_total":0,"final":null,"last":{"status":"blocked","attempt":3}}
            """))).GetSessionAsync(Url, "pre-0001", Ct);
        Assert.Equal(("active", true, "blocked", 3), (active.State, active.Connected, active.LastStatus, active.LastAttempt));
        Assert.Null(active.Final);

        var stop = new Stub(_ => Json(200, """{"session_id":"mon-0001","status":"stopped","violations":[]}"""));
        var final = await Client(stop).StopAsync(Url, "mon-0001", "exam submitted", Ct);
        Assert.Equal(AiSessionStatus.Stopped, AiResults.MonitoringStatus(final));
        Assert.Equal("""{"session_id":"mon-0001","reason":"exam submitted"}""", Assert.Single(stop.Requests).Body);

        Assert.Equal(2, (await Client(new Stub(_ => Json(200, """{"session_id":"mon-0001","violations":[{},{}]}""")))
            .ViolationsAsync(Url, "mon-0001", Ct)).Count);
    }

    [Fact]
    public async Task Evidence_NotReady_NotFound_AndSaved()
    {
        var notReady = await Client(new Stub(_ => Json(409, """{"status":"error","error":"video_not_ready"}""")))
            .DownloadEvidenceAsync(Url, "mon-0001", "v0001", AiEvidenceKind.Video, Ct);
        Assert.Equal(AiEvidenceOutcome.NotReady, notReady.Outcome);
        var missing = await Client(new Stub(_ => Json(404, """{"status":"error","error":"evidence_not_found"}""")))
            .DownloadEvidenceAsync(Url, "mon-0001", "v0001", AiEvidenceKind.Screenshot, Ct);
        Assert.Equal(AiEvidenceOutcome.NotFound, missing.Outcome);

        var stub = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([9, 8, 7]) { Headers = { ContentType = new("video/mp4") } } });
        var saved = await Client(stub).DownloadEvidenceAsync(Url, "mon-0001", "v0001", AiEvidenceKind.Video, Ct);
        Assert.Equal((AiEvidenceOutcome.Saved, "video/mp4"), (saved.Outcome, saved.ContentType));
        Assert.Equal([9, 8, 7], saved.Content);
        Assert.Equal("https://ai-1.test/sessions/mon-0001/evidence/v0001/video", Assert.Single(stub.Requests).Uri);

        // A file of another type is not stored.
        await Assert.ThrowsAsync<AiServiceException>(() => Client(stub).DownloadEvidenceAsync(Url, "mon-0001", "v0001", AiEvidenceKind.Screenshot, Ct));
    }

    private static ExamoraAiClient Client(Stub stub, int timeoutSeconds = 30) =>
        new(new HttpClient(stub), Options.Create(new AiProctoringOptions
        {
            Enabled = true,
            ApiKey = Key,
            WebhookSecret = Key,
            RequestTimeoutSeconds = timeoutSeconds,
            Instances = [new AiInstanceOptions { Url = Url, WsUrl = "wss://ai-1.test" }],
        }), NullLogger<ExamoraAiClient>.Instance);

    private static HttpResponseMessage Json(int status, string body) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record Sent(HttpMethod Method, string Uri, string? Key, string Body);

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        public TimeSpan Delay { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Sent(request.Method, request.RequestUri!.ToString(),
                request.Headers.TryGetValues("X-API-Key", out var key) ? key.Single() : null,
                request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            await Task.Delay(Delay, cancellationToken);
            return answer(request);
        }
    }
}
