namespace ExamProctoring.Application.Accounts;

// 202 body of POST /api/admin/instructors/{id}/activation-email (TL-A). The link itself is only in the email.
public sealed record ActivationEmailResponse(string Message, DateTimeOffset LinkExpiresAt);
