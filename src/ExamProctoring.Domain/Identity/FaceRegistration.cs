namespace ExamProctoring.Domain.Identity;

// A student's reference face (Sprint 2): one photo, checked by the AI service (one live face of usable quality) before it
// is accepted, then stored encrypted outside the web root under a random StorageKey, like identity documents. At most one
// per student; an admin can remove it so the student registers again. The photo is never part of an API response.
public class FaceRegistration
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string StorageKey { get; set; } = string.Empty;

    // image/jpeg or image/png, detected from the content.
    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public DateTimeOffset RegisteredAt { get; set; }

    // The student themself, or the admin who registered the face for them.
    public Guid RegisteredById { get; set; }

    // What the AI service reported when the photo was accepted (for audits; no biometric data).
    public decimal? QualityScore { get; set; }

    public decimal? LivenessScore { get; set; }

    public string? Model { get; set; }
}
