namespace ExamProctoring.Domain.Notifications;

// An email waiting to be sent, or the record of one that was (the email outbox). It is saved in the same transaction as
// the change that caused it, so a password reset token and its email are stored together or not at all, and an email
// survives a restart. The body can hold a one-time link, so it is stored encrypted and erased as soon as the email is
// sent, skipped or given up. Delivery errors keep only the exception type, never the server's message.
public class EmailOutboxMessage
{
    public const int KindMaxLength = 50;
    public const int ToAddressMaxLength = 256;
    public const int SubjectMaxLength = 200;
    public const int LastErrorMaxLength = 200;

    public Guid Id { get; set; }

    // EmailKinds: what the email is for, for support and statistics.
    public string Kind { get; set; } = EmailKinds.General;

    public string ToAddress { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    // The text and HTML bodies, encrypted with Data Protection. Null once the email is sent, skipped or failed.
    public string? ProtectedBody { get; set; }

    public EmailOutboxStatus Status { get; set; } = EmailOutboxStatus.Pending;

    // Delivery attempts so far (counted when an attempt starts).
    public int Attempts { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // The earliest time of the next attempt (retry with a growing delay).
    public DateTimeOffset NextAttemptAt { get; set; }

    // Set while a worker is sending it, so two workers never send the same email. An expired lock is taken over.
    public DateTimeOffset? LockedUntil { get; set; }

    // After this time the email is no longer useful (for example a reset link that has expired) and is skipped.
    public DateTimeOffset? ExpiresAt { get; set; }

    // When it reached Sent, Skipped or Failed. Finished emails are deleted after Email:Outbox:RetentionDays.
    public DateTimeOffset? CompletedAt { get; set; }

    // Why the last attempt failed or why it was skipped: an exception type or a short code, never a message.
    public string? LastError { get; set; }
}

public enum EmailOutboxStatus
{
    Pending,
    Sent,
    // Not sent on purpose: email delivery is disabled, or the email expired before it could be sent.
    Skipped,
    // Every attempt failed (Email:Outbox:MaxAttempts), or the body could not be decrypted.
    Failed
}

public static class EmailKinds
{
    public const string General = "general";
    public const string PasswordReset = "password_reset";
    public const string AdminPasswordReset = "admin_password_reset";
    public const string InstructorActivation = "instructor_activation";
    public const string StudentActivation = "student_activation";
    // A new imported student's account email: university email and initial password (TL-B).
    public const string StudentAccountCreated = "student_account_created";
    public const string EmailConfirmation = "email_confirmation";
}
