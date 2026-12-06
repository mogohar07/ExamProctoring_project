namespace ExamProctoring.Application.Accounts;

// 202 body of POST /api/admin/accounts/{id}/password-reset (U-10). The link itself goes only to the account owner's
// email; it is never returned to the Admin.
public sealed record PasswordResetEmailResponse(string Message, DateTimeOffset LinkExpiresAt);
