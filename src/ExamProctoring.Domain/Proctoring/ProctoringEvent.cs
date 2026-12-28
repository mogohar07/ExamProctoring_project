namespace ExamProctoring.Domain.Proctoring;

// The event catalog (architecture §5.4). The browser reports its own events (tab switch, fullscreen, ...); the Examora AI
// service's camera warnings arrive by webhook, and their screenshots and clips are copied into private storage
// (AiEvidenceFile). HeartbeatMissed is recorded by the server when the exam page stops checking in.
public enum ProctoringEventType
{
    TabOrWindowSwitch,
    FullscreenExit,
    CopyPasteAttempt,
    ContextMenuAttempt,
    ScreenshotKeyPressed,
    NoFaceDetected,
    MultipleFacesDetected,
    LookingAway,
    VoiceDetected,
    CameraOrMicLost,
    HeartbeatMissed,

    // Phase 13: reported by the exam client from the AI detection service's result (the server never invents a
    // detection; it stores what the client reports, with the service's confidence and evidence reference).
    PhoneDetected,
    SpoofSuspected,

    // The Examora AI service (docs/EXAMORA_AI_INTEGRATION.md): its random identity check during the exam confirmed another
    // person than the registered student. Recorded by the server from the AI service's warning; never sent by the browser.
    IdentityMismatch,

    // An AI service warning of a type this backend does not know yet (kept, with the AI's type in AiEventType).
    OtherAiWarning,
}

public enum ProctoringEventSource
{
    Browser,
    Server,
}

// The instructor's review of one event (the mobile app calls these incidents).
public enum IncidentDecision
{
    Pending,
    Dismissed,
    Confirmed,
}

public class ProctoringEvent
{
    public const int DetailsMaxLength = 500;
    public const int NoteMaxLength = 1000;
    public const int EvidenceReferenceMaxLength = 300;

    public Guid Id { get; set; }

    public Guid AttemptId { get; set; }

    public ProctoringEventType EventType { get; set; }

    public ProctoringEventSource Source { get; set; }

    // When the browser says it happened (informational; the server time is ReceivedAt).
    public DateTimeOffset? ClientOccurredAt { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    // The configured weight at the time (a snapshot: later configuration changes do not rewrite history).
    public int Weight { get; set; }

    // Whether it raised the attempt's WarningCount.
    public bool CountedAsWarning { get; set; }

    public string? Details { get; set; }

    // Phase 13: the AI detection service's confidence for this detection (0 to 1), when the client reports one.
    public decimal? Confidence { get; set; }

    // Phase 13: an opaque reference to the evidence kept by the AI service or the exam client (for example a
    // snapshot id). The server stores only this reference, never images, video or audio.
    public string? EvidenceReference { get; set; }

    // The Examora AI service's warning this event was made from (null for browser events): its session, its id within
    // the session (V001, ...; unique per session), its event type and running warning number. Evidence: AiEvidenceFile.
    public Guid? AiSessionId { get; set; }

    public string? AiViolationId { get; set; }

    public string? AiEventType { get; set; }

    public int? AiWarningNumber { get; set; }

    public IncidentDecision Decision { get; set; } = IncidentDecision.Pending;

    public Guid? DecidedById { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public string? DecisionNote { get; set; }
}

// The student's consent to proctoring for one exam, given on the website before the attempt starts.
public class ProctoringConsent
{
    public Guid ExamId { get; set; }

    public Guid StudentId { get; set; }

    public DateTimeOffset ConsentedAt { get; set; }
}
