namespace ExamProctoring.Application.Common;

// Instructor activation links (Phase 10, TL-A). The link goes to {PasswordReset:FrontendBaseUrl}/activate-account, the
// same React app as the password reset link.
public sealed class AccountActivationOptions
{
    public const string SectionName = "AccountActivation";

    // How long an activation link stays valid.
    public int TokenHours { get; set; } = 72;

    // At most this many activation emails per account per hour (the email at creation counts).
    public int MaxEmailsPerHour { get; set; } = 3;
}
