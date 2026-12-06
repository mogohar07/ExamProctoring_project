namespace ExamProctoring.Domain.Users;

// A single-use instructor activation link (TL-A). Only the SHA-256 hash of the token is stored; the token itself exists
// only in the email. Used once (UsedAt), or never after ExpiresAt. Sending a new link sets UsedAt on the older ones.
public class AccountActivationToken
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    // SHA-256 of the token, 64 hex characters.
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    // Set when the token was used, or when it was cancelled by a newer link or by the account being deactivated.
    public DateTimeOffset? UsedAt { get; set; }
}
