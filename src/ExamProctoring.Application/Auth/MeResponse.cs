namespace ExamProctoring.Application.Auth;

// GET /api/auth/me (§6.9): the caller's own account. No password data, security stamp or lockout details.
// UsesInitialPassword: see TokenResponse. EmailConfirmed (U-9): false for a self-registered student who has not opened
// the confirmation link yet (POST /api/auth/confirm-email/resend sends a new one).
public sealed record MeResponse(Guid Id, string FullName, string Email, string Role, bool MustChangePassword,
    bool UsesInitialPassword, bool EmailConfirmed);
