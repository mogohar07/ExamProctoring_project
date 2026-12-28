namespace ExamProctoring.Domain.Proctoring;

// The Examora AI service (docs/EXAMORA_AI_INTEGRATION.md): the student's browser streams the camera to it over a
// WebSocket; this backend only creates and stops its sessions, receives its results (webhook and reconciliation), stores
// the warnings and evidence and makes every decision. One row per AI session.
public enum AiSessionKind
{
    // Program 1: anti-spoofing, head-turn challenge and face recognition before the exam.
    PreExam,

    // Program 2: random identity checks, faces, phone and eye tracking during the attempt.
    Monitoring,
}

public enum AiSessionStatus
{
    // Created on the AI service and not finished yet.
    Active,

    // Pre-exam: the backend checked the final result itself and the student is verified.
    Passed,

    // Pre-exam: finished without verification; the student may start a new verification.
    Failed,

    // Pre-exam: every attempt was used (the Admin's setting). A new verification needs a staff reset.
    Blocked,

    // Monitoring: stopped (submitted, time up, warning limit, connection lost or stopped by the service).
    Stopped,

    // Monitoring: the AI service ended the exam (more than one face for 10 s).
    Terminated,

    // The AI service no longer knows the session (it restarted or the result expired before it was read).
    Lost,
}

public class AiSession
{
    public const int SessionIdMaxLength = 64;
    public const int UrlMaxLength = 300;
    public const int ReasonMaxLength = 200;

    public Guid Id { get; set; }

    // The id sent to the AI service: random, unique, never reused ("pre-" or "mon-" and 32 hex characters).
    public string SessionId { get; set; } = string.Empty;

    public AiSessionKind Kind { get; set; }

    public Guid StudentId { get; set; }

    public Guid ExamId { get; set; }

    // Monitoring: the attempt it watches.
    public Guid? AttemptId { get; set; }

    // Monitoring: the passed pre-exam session it was created from.
    public string? PreExamSessionId { get; set; }

    // The AI instance that owns the session: every later call goes there, and the browser connects to its WsUrl.
    public string InstanceUrl { get; set; } = string.Empty;

    public string WsUrl { get; set; } = string.Empty;

    // The one-session client token, encrypted (Data Protection), so a reloaded exam page can reconnect to the same
    // session. Never logged and never returned to anyone but the session's student.
    public string? ClientTokenProtected { get; set; }

    public AiSessionStatus Status { get; set; } = AiSessionStatus.Active;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    // The AI service's final result (JSON), as read by this backend.
    public string? FinalResult { get; set; }

    // Pre-exam: verification attempts used in this session (from the final result or the latest status).
    public int? Attempts { get; set; }

    // Pre-exam: of these, the ones used before the AI service's last proctor reset. Its live counter starts from 0 again.
    public int AttemptsBeforeReset { get; set; }

    // Monitoring: a stop to send (submitted, time up, warning limit). The background job sends it and retries.
    public DateTimeOffset? StopRequestedAt { get; set; }

    public string? StopReason { get; set; }

    // The last time the reconciliation job read the session from the AI service.
    public DateTimeOffset? LastCheckedAt { get; set; }

    // Pre-exam: a staff member allowed new attempts after the session was blocked.
    public DateTimeOffset? ResetAt { get; set; }

    public Guid? ResetById { get; set; }
}

// One webhook delivery from the AI service, kept so that a repeated delivery_id is ignored.
public class AiWebhookDelivery
{
    public const int DeliveryIdMaxLength = 64;
    public const int EventMaxLength = 40;

    public string DeliveryId { get; set; } = string.Empty;

    public string Event { get; set; } = string.Empty;

    public string? SessionId { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }
}

public enum AiEvidenceKind
{
    Screenshot,
    Video,
}

public enum AiEvidenceStatus
{
    // Waiting to be copied from the AI service (the video is written a few seconds after the warning).
    Pending,

    // Copied into this backend's private storage (encrypted).
    Saved,

    // Not available: the AI service failed to write it, no longer has it, or it was not ready in time.
    Failed,
}

// A screenshot or video clip of one AI warning, copied from the AI service (which keeps it about an hour only).
public class AiEvidenceFile
{
    public const int ViolationIdMaxLength = 32;
    public const int ErrorMaxLength = 200;

    public Guid Id { get; set; }

    // The warning (ProctoringEvent) it belongs to.
    public Guid ProctoringEventId { get; set; }

    public Guid AiSessionId { get; set; }

    public string ViolationId { get; set; } = string.Empty;

    public AiEvidenceKind Kind { get; set; }

    public AiEvidenceStatus Status { get; set; } = AiEvidenceStatus.Pending;

    // The key of the encrypted file in the private document store (32 hex characters).
    public string? StorageKey { get; set; }

    public string? ContentType { get; set; }

    public long? SizeBytes { get; set; }

    public int Tries { get; set; }

    public DateTimeOffset QueuedAt { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? SavedAt { get; set; }

    public string? LastError { get; set; }
}
