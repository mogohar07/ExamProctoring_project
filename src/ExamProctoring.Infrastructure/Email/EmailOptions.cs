namespace ExamProctoring.Infrastructure.Email;

// Email delivery settings, bound from "Email". No secrets belong in appsettings.json: set Email:Smtp:Password with User
// Secrets in development and an environment variable (Email__Smtp__Password) in production.
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    // Disabled (nothing is sent: queued emails are marked Skipped, without their content being logged), Pickup (each
    // email is written as an .eml file to PickupDirectory; Development environment only, see EmailOptionsValidator) or
    // Smtp.
    public EmailDeliveryMode Mode { get; set; } = EmailDeliveryMode.Disabled;

    public string FromAddress { get; set; } = "no-reply@examora.local";

    public string FromName { get; set; } = "Examora";

    public string PickupDirectory { get; set; } = "App_Data/mail-pickup";

    public SmtpSettings Smtp { get; set; } = new();

    public EmailOutboxSettings Outbox { get; set; } = new();
}

public enum EmailDeliveryMode
{
    Disabled,
    Pickup,
    Smtp
}

public sealed class SmtpSettings
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    // STARTTLS/TLS. Only turn off for a local test server.
    public bool EnableSsl { get; set; } = true;

    public string? UserName { get; set; }

    public string? Password { get; set; }

    public int TimeoutSeconds { get; set; } = 30;
}

// The database email outbox (Email:Outbox): how often the worker looks for emails, and how failures are retried.
public sealed class EmailOutboxSettings
{
    // How often the worker looks for emails that are due.
    public int PollSeconds { get; set; } = 10;

    // Emails sent per pass.
    public int BatchSize { get; set; } = 20;

    // Attempts before an email is marked Failed.
    public int MaxAttempts { get; set; } = 6;

    // The delay after the first failure; it doubles after each further failure, up to MaxRetryDelayMinutes.
    public int RetryBaseSeconds { get; set; } = 30;

    public int MaxRetryDelayMinutes { get; set; } = 60;

    // How long one worker holds an email while sending it. An email whose worker stopped is retried after this.
    public int LockSeconds { get; set; } = 120;

    // Sent, skipped and failed emails are deleted after this many days.
    public int RetentionDays { get; set; } = 30;

    public bool IsValid() =>
        PollSeconds is >= 1 and <= 3600
        && BatchSize is >= 1 and <= 500
        && MaxAttempts is >= 1 and <= 50
        && RetryBaseSeconds is >= 1 and <= 3600
        && MaxRetryDelayMinutes is >= 1 and <= 1440
        && LockSeconds is >= 30 and <= 3600
        && RetentionDays is >= 1 and <= 3650;
}
