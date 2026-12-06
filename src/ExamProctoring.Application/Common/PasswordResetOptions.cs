namespace ExamProctoring.Application.Common;

// Password recovery settings, bound from "PasswordReset" and validated at startup.
public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";

    // How long a reset link stays valid.
    public int TokenMinutes { get; set; } = 30;

    // The React app's address; the link is {FrontendBaseUrl}/reset-password?token=... Must be https except for localhost.
    public string FrontendBaseUrl { get; set; } = "http://localhost:5173";

    // At most this many reset emails per account per hour; further requests are answered the same way but send nothing.
    public int MaxRequestsPerHour { get; set; } = 3;
}
