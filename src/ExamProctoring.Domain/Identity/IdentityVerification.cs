namespace ExamProctoring.Domain.Identity;

// One pre-exam identity check (Sprint 2): a live photo compared by the AI service with the student's reference face, with
// liveness (anti-spoofing). Every check is stored with its scores and the thresholds the service used, so the decision can
// be audited; the live photo itself is not stored. A passed check allows the student to start (or resume) that exam until
// ExpiresAt.
public class IdentityVerification
{
    public Guid Id { get; set; }

    public Guid ExamId { get; set; }

    public Guid StudentId { get; set; }

    public DateTimeOffset CheckedAt { get; set; }

    public bool Verified { get; set; }

    // Comma-separated problem codes from the AI service (no_face, multiple_faces, face_mismatch, spoof_suspected, ...).
    public string? Problems { get; set; }

    public int? FaceCount { get; set; }

    public decimal? MatchDistance { get; set; }

    public decimal? MatchThreshold { get; set; }

    public decimal? LivenessScore { get; set; }

    public decimal? LivenessThreshold { get; set; }

    public string? Model { get; set; }

    // The end of the window in which a passed check lets the student start or resume the exam.
    public DateTimeOffset? ExpiresAt { get; set; }
}
