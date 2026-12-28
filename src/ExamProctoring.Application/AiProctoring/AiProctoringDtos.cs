namespace ExamProctoring.Application.AiProctoring;

// What the student's browser gets to connect its camera to the AI service, and nothing more: the instance's wss:// base
// address, the session's WebSocket path and its one-session token. ToString never prints the token.
public sealed record AiConnectionResponse(string AiServerUrl, string WebsocketPath, string ClientToken)
{
    public override string ToString() => $"AiConnectionResponse {{ AiServerUrl = {AiServerUrl}, WebsocketPath = {WebsocketPath} }}";
}

// GET /api/exams/{id}/pre-exam. Status: none, active, blocked, passed, failed, photo_unusable (the registered card photo
// needs exactly one clear face: upload it again), setup_error (the AI service could not run the check) or lost, decided by
// the backend, which read the AI service itself. VerifiedUntil: the end of the window in which a passed verification lets the student start.
public sealed record PreExamStatusResponse(string Status, bool Verified, DateTimeOffset? VerifiedUntil, int? Attempts, int MaxAttempts);

// Staff: the AI sessions of one exam.
public sealed record AiSessionSummary(
    string SessionId,
    string Kind,
    Guid StudentId,
    string StudentName,
    Guid? AttemptId,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    int? Attempts,
    string? StopReason,
    int Warnings,
    DateTimeOffset? ResetAt);

public sealed record AiSessionListResponse(Guid ExamId, IReadOnlyList<AiSessionSummary> Items);

public sealed record PreExamResetResponse(bool Reset, string? SessionId);

// One evidence file of an incident (the file itself: GET /api/incidents/{id}/evidence/{kind}).
public sealed record IncidentEvidence(string Kind, string Status);

public sealed record AiEvidenceContent(byte[] Content, string ContentType, string FileName);

public enum AiWebhookOutcome
{
    Accepted,
    Duplicate,
    Ignored,
    NotConfigured,
    InvalidSignature,
    BadRequest,
}
