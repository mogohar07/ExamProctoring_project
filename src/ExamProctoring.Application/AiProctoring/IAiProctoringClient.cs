using System.Text.Json;

namespace ExamProctoring.Application.AiProctoring;

// Every call to the Examora AI service (docs/EXAMORA_AI_INTEGRATION.md §4). One implementation: ExamoraAiClient (HTTP,
// X-API-Key, timeout). A failure throws AiServiceException with the service's error code, or with status 0 when the
// service could not be reached or answered outside the contract. Images, tokens and the key are never logged.
public interface IAiProctoringClient
{
    // AiProctoring:Enabled with its instances and secrets (a test stand-in decides for itself).
    bool IsEnabled { get; }

    // GET /health (no key needed). Null when the instance cannot be reached in time or is not usable.
    Task<AiInstanceHealth?> HealthAsync(string instanceUrl, CancellationToken ct);

    // POST /pre-exam
    Task<AiCreatedSession> CreatePreExamAsync(string instanceUrl, AiSessionIds ids, byte[] referenceImage, CancellationToken ct);

    // POST /exam-monitoring
    Task<AiCreatedSession> CreateMonitoringAsync(
        string instanceUrl, AiSessionIds ids, string preExamSessionId, AiMonitoringOptions options, CancellationToken ct);

    // GET /sessions/{id}. Throws AiServiceException 404 session_not_found when the service no longer knows it.
    Task<AiSessionState> GetSessionAsync(string instanceUrl, string sessionId, CancellationToken ct);

    // POST /pre-exam/{id}/proctor-reset: whether the session was blocked and got new attempts.
    Task<bool> ProctorResetAsync(string instanceUrl, string sessionId, CancellationToken ct);

    // POST /stop-monitoring, for a session of either kind: the final result (the same one when called again).
    Task<JsonElement> StopAsync(string instanceUrl, string sessionId, string reason, CancellationToken ct);

    // GET /sessions/{id}/violations
    Task<IReadOnlyList<JsonElement>> ViolationsAsync(string instanceUrl, string sessionId, CancellationToken ct);

    // GET /sessions/{id}/evidence/{violationId}/screenshot|video
    Task<AiEvidenceDownload> DownloadEvidenceAsync(
        string instanceUrl, string sessionId, string violationId, Domain.Proctoring.AiEvidenceKind kind, CancellationToken ct);
}

public sealed record AiSessionIds(string StudentId, string ExamId, string SessionId);

public sealed record AiMonitoringOptions(bool PhoneDetection, bool EyeTracking, bool Evidence, int? TestModeIntervalSeconds);

public sealed record AiInstanceHealth(bool ModelsReady, int ActiveSessions, int MaxSessions)
{
    public int FreeSlots => Math.Max(0, MaxSessions - ActiveSessions);
}

// POST /pre-exam and /exam-monitoring. ClientToken goes to the session's student only; ToString never prints it.
public sealed record AiCreatedSession(string SessionId, string Program, string WebsocketPath, string ClientToken, int TokenExpiresInSeconds)
{
    public override string ToString() => $"AiCreatedSession {{ SessionId = {SessionId}, Program = {Program}, WebsocketPath = {WebsocketPath} }}";
}

// GET /sessions/{id}: State is "active" or "finished"; Final is the final result once finished; LastStatus is the latest
// per-frame status (pre-exam: loading, in_progress, challenge, blocked, success, failed, setup_error).
public sealed record AiSessionState(
    string SessionId, string StudentId, string ExamId, string State, bool Connected, string? LastStatus, int? LastAttempt, JsonElement? Final);

public enum AiEvidenceOutcome
{
    Saved,
    // 409 video_not_ready: the clip is still being written.
    NotReady,
    // 404: the service has no such file (or no longer has the session).
    NotFound,
}

public sealed record AiEvidenceDownload(AiEvidenceOutcome Outcome, byte[]? Content, string? ContentType)
{
    public override string ToString() => $"AiEvidenceDownload {{ Outcome = {Outcome}, Length = {Content?.Length ?? 0}, ContentType = {ContentType} }}";
}

// An answer of the AI service that is not a success: Status is its HTTP status (0: unreachable, timeout, or a response
// outside the contract) and Code its error code ("session_exists", "server_full", ...).
public sealed class AiServiceException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;

    public string Code { get; } = code;

    public bool IsUnavailable => Status is 0 or >= 500 && Code != AiErrorCodes.ServerFull;
}

public static class AiErrorCodes
{
    public const string Unavailable = "unavailable";
    public const string ServerFull = "server_full";
    public const string SessionExists = "session_exists";
    public const string SessionNotFound = "session_not_found";
    public const string PreExamRequired = "pre_exam_required";
    public const string PreExamNotPassed = "pre_exam_not_passed";
    public const string ReferenceImageRequired = "reference_image_required";
    public const string InvalidFrame = "invalid_frame";
    public const string SetupError = "setup_error";
    public const string SessionFinished = "session_finished";
    public const string VideoNotReady = "video_not_ready";
    public const string Unauthorized = "unauthorized";
}
