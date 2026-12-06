namespace ExamProctoring.Domain.Proctoring;

// The event catalog (architecture §5.4). Detection runs in the browser; only events are sent and stored, never video,
// audio or screenshots. HeartbeatMissed is recorded by the server when the exam page stops checking in.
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
