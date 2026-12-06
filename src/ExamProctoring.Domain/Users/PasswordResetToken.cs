namespace ExamProctoring.Domain.Users;

// A single-use password reset link (POST /api/auth/forgot-password). Only the SHA-256 hash of the token is stored; the
// token itself exists only in the email. Used once (UsedAt), or never after ExpiresAt.
public class PasswordResetToken
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    // SHA-256 of the token, 64 hex characters.
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    // Set when the token was used, or when it was invalidated because another token of the user was used.
    public DateTimeOffset? UsedAt { get; set; }
}
