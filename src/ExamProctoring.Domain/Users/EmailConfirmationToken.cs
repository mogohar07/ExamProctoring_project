namespace ExamProctoring.Domain.Users;

// A single-use link that confirms a self-registered student's email (U-9). Same rules as activation links: only the
// SHA-256 hash is stored, it is used once or never after ExpiresAt, and a newer link cancels the older ones.
public class EmailConfirmationToken
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    // SHA-256 of the token, 64 hex characters.
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }
}
