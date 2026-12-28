using System.Text.Json;
using System.Text.Json.Nodes;
using ExamProctoring.Application.AiProctoring;
using ExamProctoring.Domain.Proctoring;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Stands in for the Examora AI service instances in tests (off unless a test turns it on). It keeps sessions in memory
// like the real service, answers with the same error codes, and records what the API asked for.
public sealed class FakeAiProctoringClient : IAiProctoringClient
{
    public const string First = "http://ai-1.test";
    public const string Second = "http://ai-2.test";

    public bool Enabled { get; private set; }

    public bool IsEnabled => Enabled;

    public Dictionary<string, FakeAiSession> Sessions { get; } = [];

    // GET /health per instance; null means unreachable.
    public Dictionary<string, AiInstanceHealth?> Health { get; } = [];

    // An instance that answers 503 server_full although its health looked free.
    public HashSet<string> Full { get; } = [];

    // Every call fails as if the service could not be reached.
    public bool Down { get; set; }

    // Evidence answers by "sessionId/violationId/kind"; anything else is 404.
    public Dictionary<string, Queue<AiEvidenceDownload>> Evidence { get; } = [];

    public IDisposable TurnOn()
    {
        Sessions.Clear();
        Evidence.Clear();
        Full.Clear();
        Down = false;
        Health[First] = new AiInstanceHealth(true, 1, 4);
        Health[Second] = new AiInstanceHealth(true, 3, 4);
        Enabled = true;
        return new Off(this);
    }

    public FakeAiSession Latest(AiSessionKind kind) => Sessions.Values.Last(s => s.Kind == kind);

    public Task<AiInstanceHealth?> HealthAsync(string instanceUrl, CancellationToken ct) =>
        Task.FromResult(Down ? null : Health.GetValueOrDefault(instanceUrl));

    public Task<AiCreatedSession> CreatePreExamAsync(string instanceUrl, AiSessionIds ids, byte[] referenceImage, CancellationToken ct) =>
        Create(instanceUrl, ids, AiSessionKind.PreExam, session => session.Reference = referenceImage);

    public Task<AiCreatedSession> CreateMonitoringAsync(
        string instanceUrl, AiSessionIds ids, string preExamSessionId, AiMonitoringOptions options, CancellationToken ct)
    {
        if (Sessions.GetValueOrDefault(preExamSessionId) is not { Final: { } final } pre || pre.InstanceUrl != instanceUrl
            || final["access_granted"]?.GetValue<bool>() != true)
            throw new AiServiceException(403, AiErrorCodes.PreExamNotPassed, "no passed pre-exam");
        return Create(instanceUrl, ids, AiSessionKind.Monitoring, session =>
        {
            session.PreExamSessionId = preExamSessionId;
            session.Options = options;
        });
    }

    public Task<AiSessionState> GetSessionAsync(string instanceUrl, string sessionId, CancellationToken ct)
    {
        var session = Find(instanceUrl, sessionId);
        return Task.FromResult(new AiSessionState(sessionId, session.Ids.StudentId, session.Ids.ExamId, session.Final is null ? "active" : "finished",
            true, session.LastStatus, session.LastAttempt, session.Final is null ? null : Element(session.Final)));
    }

    // As the real service: only a blocked session is reset, and its last status keeps saying "blocked, attempt 3" until the
    // next frame (FakeAiSession.Frame).
    public Task<bool> ProctorResetAsync(string instanceUrl, string sessionId, CancellationToken ct)
    {
        var session = Find(instanceUrl, sessionId);
        if (session.Final is not null)
            throw new AiServiceException(409, AiErrorCodes.SessionFinished, "finished");
        return Task.FromResult(session.Reset());
    }

    public Task<JsonElement> StopAsync(string instanceUrl, string sessionId, string reason, CancellationToken ct)
    {
        var session = Find(instanceUrl, sessionId);
        session.StopReasons.Add(reason);
        session.Final ??= session.Kind == AiSessionKind.PreExam
            ? session.PreExamFinal(passed: false, attempts: session.Checks)
            : session.MonitoringFinal("stopped");
        return Task.FromResult(Element(session.Final));
    }

    public Task<IReadOnlyList<JsonElement>> ViolationsAsync(string instanceUrl, string sessionId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JsonElement>>([.. Find(instanceUrl, sessionId).Violations.Select(Element)]);

    public Task<AiEvidenceDownload> DownloadEvidenceAsync(
        string instanceUrl, string sessionId, string violationId, AiEvidenceKind kind, CancellationToken ct)
    {
        if (Down)
            throw new AiServiceException(0, AiErrorCodes.Unavailable, "down");
        var answers = Evidence.GetValueOrDefault($"{sessionId}/{violationId}/{kind}");
        return Task.FromResult(answers is null || answers.Count == 0
            ? new AiEvidenceDownload(AiEvidenceOutcome.NotFound, null, null)
            : answers.Count == 1 ? answers.Peek() : answers.Dequeue());
    }

    private Task<AiCreatedSession> Create(string instanceUrl, AiSessionIds ids, AiSessionKind kind, Action<FakeAiSession> set)
    {
        if (Down)
            throw new AiServiceException(0, AiErrorCodes.Unavailable, "down");
        if (Full.Contains(instanceUrl))
            throw new AiServiceException(503, AiErrorCodes.ServerFull, "full");
        if (Sessions.ContainsKey(ids.SessionId))
            throw new AiServiceException(409, AiErrorCodes.SessionExists, "exists");
        var session = new FakeAiSession(instanceUrl, ids, kind);
        set(session);
        Sessions[ids.SessionId] = session;
        return Task.FromResult(new AiCreatedSession(ids.SessionId, kind == AiSessionKind.PreExam ? "pre_exam" : "exam_monitoring",
            (kind == AiSessionKind.PreExam ? "/ws/pre-exam/" : "/ws/exam-monitoring/") + ids.SessionId, session.Token, 900));
    }

    private FakeAiSession Find(string instanceUrl, string sessionId)
    {
        if (Down)
            throw new AiServiceException(0, AiErrorCodes.Unavailable, "down");
        return Sessions.TryGetValue(sessionId, out var session) && session.InstanceUrl == instanceUrl
            ? session
            : throw new AiServiceException(404, AiErrorCodes.SessionNotFound, "not found");
    }

    public static JsonElement Element(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement;

    private sealed class Off(FakeAiProctoringClient client) : IDisposable
    {
        public void Dispose() => client.Enabled = false;
    }
}

public sealed class FakeAiSession(string instanceUrl, AiSessionIds ids, AiSessionKind kind)
{
    public string InstanceUrl { get; } = instanceUrl;

    public AiSessionIds Ids { get; } = ids;

    public AiSessionKind Kind { get; } = kind;

    public string Token { get; } = $"client-token-{Guid.NewGuid():N}";

    public byte[]? Reference { get; set; }

    public string? PreExamSessionId { get; set; }

    public AiMonitoringOptions? Options { get; set; }

    public string? LastStatus { get; set; } = "in_progress";

    public int? LastAttempt { get; set; }

    // The rule of the real service: three failed attempts, then blocked until a proctor reset.
    public const int AttemptsBeforeBlock = 3;

    // Every failed attempt of the session, also those before a reset (the final result counts them all).
    public int Checks { get; private set; }

    private int _attempts;

    // The student fails one attempt and the browser sends the next frame.
    public void FailOne()
    {
        if (_attempts == AttemptsBeforeBlock)
            throw new InvalidOperationException("A blocked session starts no attempt.");
        _attempts++;
        Checks++;
        Frame();
    }

    public void Frame()
    {
        LastStatus = _attempts == AttemptsBeforeBlock ? "blocked" : "in_progress";
        LastAttempt = _attempts;
    }

    public bool Reset()
    {
        if (_attempts != AttemptsBeforeBlock)
            return false;
        _attempts = 0;
        Resets++;
        return true;
    }

    public JsonObject? Final { get; set; }

    public List<JsonObject> Violations { get; } = [];

    public List<string> StopReasons { get; } = [];

    public int Resets { get; set; }

    // The shapes of the real service (docs/API.md of the AI repository).
    public JsonObject PreExamFinal(bool passed, int attempts = 1) => With(new JsonObject
    {
        ["program"] = "pre_exam",
        ["status"] = passed ? "success" : "failed",
        ["face_verified"] = passed,
        ["liveness_passed"] = passed,
        ["access_granted"] = passed,
        ["done"] = true,
        ["result"] = new JsonObject { ["verified"] = passed, ["attempts"] = attempts, ["identity_distance"] = passed ? 0.31 : 0.92 },
    });

    public JsonObject MonitoringFinal(string status) => With(new JsonObject
    {
        ["program"] = "exam_monitoring",
        ["status"] = status,
        ["done"] = true,
        ["terminated"] = status == "terminated",
        ["termination_reason"] = status == "terminated" ? "more than one face" : null,
        ["summary"] = new JsonObject(),
        ["violations"] = new JsonArray([.. Violations.Select(v => (JsonNode)v.DeepClone())]),
    });

    public JsonObject Violation(string id, string type = "phone_detection", bool screenshot = true, bool video = true)
    {
        var violation = With(new JsonObject
        {
            ["violation_id"] = id,
            ["violation_type"] = type,
            ["event_type"] = "PHONE_DETECTED",
            ["warning_number"] = Violations.Count + 1,
            ["details"] = $"{type} seen",
            ["score"] = 0.87,
            ["timestamp"] = "2026-12-28T10:15:30",
            ["has_screenshot"] = screenshot,
            ["has_video"] = video,
        });
        Violations.Add(violation);
        return violation;
    }

    private JsonObject With(JsonObject json)
    {
        json["session_id"] = Ids.SessionId;
        json["student_id"] = Ids.StudentId;
        json["exam_id"] = Ids.ExamId;
        return json;
    }
}
