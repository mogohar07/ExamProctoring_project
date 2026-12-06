namespace ExamProctoring.Domain.Users;

// Values for RefreshToken.RevokedReason (nvarchar(50)), kept for auditing. Decisions never read this text:
// a rotated token is recognised by its ReplacedByTokenId. Each value is added when first used.
public static class RefreshTokenRevocationReasons
{
    // Replaced by a newer token of the same family on refresh.
    public const string Rotated = "rotated";

    // Revoked because an already-rotated token of the family was presented again.
    public const string ReuseDetected = "reuse_detected";

    // Revoked when the user logged out of that session.
    public const string Logout = "logout";

    // Revoked, with every other session of the user, when the password was changed.
    public const string PasswordChanged = "password_changed";

    // Revoked, with every other session of the user, when an admin issued a temporary password (D19). No longer written:
    // the endpoint was replaced by the reset email (U-10); kept so older rows can still be read.
    public const string TemporaryPasswordIssued = "temporary_password_issued";

    // Revoked, with every other session of the user, when an admin deactivated the account (§6.3).
    public const string AccountDeactivated = "account_deactivated";

    // Revoked, with every other session of the user, when an admin reactivated the account (§6.3).
    public const string AccountReactivated = "account_reactivated";

    // Revoked, with every other session of the user, when the password was reset with an emailed link.
    public const string PasswordReset = "password_reset";

    // Revoked, with every other session of the user, when an admin ended all sessions or changed the account's email.
    public const string AdminRevoked = "admin_revoked";
}
