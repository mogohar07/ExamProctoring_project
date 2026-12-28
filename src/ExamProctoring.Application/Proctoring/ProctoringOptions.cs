using ExamProctoring.Domain.Proctoring;

namespace ExamProctoring.Application.Proctoring;

// "Proctoring" in configuration (architecture §5.4). Weights feed the integrity score; events with CountsAsWarning
// raise the attempt's warning count, and the attempt is terminated when it reaches the exam's WarningLimit.
public sealed class ProctoringOptions
{
    public const string SectionName = "Proctoring";

    public bool RequireConsent { get; set; } = true;

    public bool TerminateAtWarningLimit { get; set; } = true;

    // The exam page sends a heartbeat about every HeartbeatIntervalSeconds; silence longer than HeartbeatGraceSeconds
    // is recorded as HeartbeatMissed.
    public int HeartbeatIntervalSeconds { get; set; } = 15;

    public int HeartbeatGraceSeconds { get; set; } = 60;

    // Integrity score (sum of weights of events not dismissed) thresholds: Low < Medium <= ... < High.
    public int MediumRiskFrom { get; set; } = 30;

    public int HighRiskFrom { get; set; } = 60;

    // Events stored per attempt; further events are still counted as warnings but not stored.
    public int MaxEventsPerAttempt { get; set; } = 500;

    public Dictionary<ProctoringEventType, int> Weights { get; set; } = new()
    {
        [ProctoringEventType.TabOrWindowSwitch] = 3,
        [ProctoringEventType.FullscreenExit] = 3,
        [ProctoringEventType.CopyPasteAttempt] = 2,
        [ProctoringEventType.ContextMenuAttempt] = 2,
        [ProctoringEventType.ScreenshotKeyPressed] = 2,
        [ProctoringEventType.NoFaceDetected] = 3,
        [ProctoringEventType.MultipleFacesDetected] = 5,
        [ProctoringEventType.LookingAway] = 2,
        [ProctoringEventType.VoiceDetected] = 3,
        [ProctoringEventType.CameraOrMicLost] = 4,
        [ProctoringEventType.HeartbeatMissed] = 2,
        [ProctoringEventType.PhoneDetected] = 5,
        [ProctoringEventType.SpoofSuspected] = 5,
        [ProctoringEventType.IdentityMismatch] = 5,
        [ProctoringEventType.OtherAiWarning] = 2,
    };

    // A lost heartbeat is often the network, so by default it affects the integrity score but is not a warning.
    public HashSet<ProctoringEventType> NotWarnings { get; set; } = [ProctoringEventType.HeartbeatMissed];

    public int WeightOf(ProctoringEventType type) => Weights.GetValueOrDefault(type, 1);

    public bool CountsAsWarning(ProctoringEventType type) => !NotWarnings.Contains(type) && WeightOf(type) > 0;

    public string RiskLevel(int score) => score >= HighRiskFrom ? "High" : score >= MediumRiskFrom ? "Medium" : "Low";
}
