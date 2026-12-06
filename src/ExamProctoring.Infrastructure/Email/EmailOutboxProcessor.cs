using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Email;

// Sends the emails of the outbox that are due, one at a time. Each email is claimed with a lock before it is sent, so
// two workers (two API instances) never send the same email. A failure is retried with a delay that doubles each time;
// after Email:Outbox:MaxAttempts the email is marked Failed. Bodies are erased once an email is finished, and finished
// emails are deleted after Email:Outbox:RetentionDays. Logs never contain the address, subject or body.
public sealed class EmailOutboxProcessor(
    AppDbContext db,
    IEmailSender sender,
    EmailBodyProtector protector,
    IOptions<EmailOptions> options,
    IClock clock,
    ILogger<EmailOutboxProcessor> logger)
{
    public const string DisabledCode = "email_disabled";
    public const string ExpiredCode = "expired";

    // Returns how many emails were handled (sent, skipped, failed or put back for a retry).
    public async Task<int> ProcessDueAsync(int maxCount, CancellationToken ct)
    {
        var settings = options.Value;
        var handled = 0;
        while (handled < maxCount)
        {
            var now = clock.UtcNow;
            var id = await db.EmailOutbox.AsNoTracking()
                .Where(m => m.Status == EmailOutboxStatus.Pending && m.NextAttemptAt <= now && (m.LockedUntil == null || m.LockedUntil <= now))
                .OrderBy(m => m.NextAttemptAt).ThenBy(m => m.CreatedAt)
                .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
            if (id is null)
                break;

            // The claim: of two workers exactly one takes the lock. The attempt is counted now, so an email whose worker
            // stops in the middle of sending still reaches MaxAttempts.
            var lockedUntil = now.AddSeconds(settings.Outbox.LockSeconds);
            var claimed = await db.EmailOutbox
                .Where(m => m.Id == id && m.Status == EmailOutboxStatus.Pending && (m.LockedUntil == null || m.LockedUntil <= now))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, lockedUntil).SetProperty(m => m.Attempts, m => m.Attempts + 1), ct);
            if (claimed == 0)
                continue;

            await HandleAsync(id.Value, settings, ct);
            handled++;
        }

        await PurgeAsync(settings, ct);
        return handled;
    }

    private async Task HandleAsync(Guid id, EmailOptions settings, CancellationToken ct)
    {
        var message = await db.EmailOutbox.AsNoTracking().SingleAsync(m => m.Id == id, ct);
        var now = clock.UtcNow;

        if (settings.Mode == EmailDeliveryMode.Disabled)
        {
            await FinishAsync(id, EmailOutboxStatus.Skipped, DisabledCode, now, ct);
            logger.LogWarning("Email delivery is disabled (Email:Mode); outbox email {EmailId} ({Kind}) was not sent.", id, message.Kind);
            return;
        }

        if (message.ExpiresAt is { } expiresAt && expiresAt <= now)
        {
            await FinishAsync(id, EmailOutboxStatus.Skipped, ExpiredCode, now, ct);
            logger.LogWarning("Outbox email {EmailId} ({Kind}) expired before it could be sent.", id, message.Kind);
            return;
        }

        string textBody;
        string? htmlBody;
        try
        {
            if (message.ProtectedBody is null)
                throw new InvalidDataException("The email has no body.");
            (textBody, htmlBody) = protector.Unprotect(message.ProtectedBody);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A body that cannot be read now never can (lost key ring): retrying would not help.
            await FinishAsync(id, EmailOutboxStatus.Failed, exception.GetType().Name, now, ct);
            logger.LogError("Outbox email {EmailId} ({Kind}) could not be read ({ExceptionType}) and was marked Failed.", id, message.Kind, exception.GetType().Name);
            return;
        }

        try
        {
            await sender.SendAsync(new EmailMessage(message.ToAddress, message.Subject, textBody, htmlBody, message.Kind, message.ExpiresAt), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopping: release the lock so the next start retries it (the attempt stays counted).
            await db.EmailOutbox.Where(m => m.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, (DateTimeOffset?)null), CancellationToken.None);
            throw;
        }
        catch (Exception exception)
        {
            var failedAt = clock.UtcNow;
            var error = Truncate(exception.GetType().Name);
            if (message.Attempts >= settings.Outbox.MaxAttempts)
            {
                await FinishAsync(id, EmailOutboxStatus.Failed, error, failedAt, ct);
                logger.LogError("Outbox email {EmailId} ({Kind}) failed {Attempts} time(s) ({ExceptionType}) and was marked Failed.",
                    id, message.Kind, message.Attempts, error);
                return;
            }

            var retryAt = failedAt.Add(RetryDelay(message.Attempts, settings.Outbox));
            await db.EmailOutbox.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(m => m.NextAttemptAt, retryAt)
                .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
                .SetProperty(m => m.LastError, error), ct);
            logger.LogWarning("Outbox email {EmailId} ({Kind}) attempt {Attempts} failed ({ExceptionType}); it will be retried.",
                id, message.Kind, message.Attempts, error);
            return;
        }

        await db.EmailOutbox.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Status, EmailOutboxStatus.Sent)
            .SetProperty(m => m.CompletedAt, clock.UtcNow)
            .SetProperty(m => m.ProtectedBody, (string?)null)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, (string?)null), ct);
    }

    // After the first failure RetryBaseSeconds, then double each time, never more than MaxRetryDelayMinutes.
    public static TimeSpan RetryDelay(int attempts, EmailOutboxSettings settings)
    {
        var maximum = TimeSpan.FromMinutes(settings.MaxRetryDelayMinutes);
        var exponent = Math.Clamp(attempts - 1, 0, 20);
        var delay = TimeSpan.FromSeconds(settings.RetryBaseSeconds * Math.Pow(2, exponent));
        return delay < maximum ? delay : maximum;
    }

    private Task FinishAsync(Guid id, EmailOutboxStatus status, string reason, DateTimeOffset now, CancellationToken ct) =>
        db.EmailOutbox.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Status, status)
            .SetProperty(m => m.CompletedAt, now)
            .SetProperty(m => m.ProtectedBody, (string?)null)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, Truncate(reason)), ct);

    private async Task PurgeAsync(EmailOptions settings, CancellationToken ct)
    {
        var cutoff = clock.UtcNow.AddDays(-settings.Outbox.RetentionDays);
        var deleted = await db.EmailOutbox.Where(m => m.Status != EmailOutboxStatus.Pending && m.CompletedAt != null && m.CompletedAt < cutoff)
            .ExecuteDeleteAsync(ct);
        if (deleted > 0)
            logger.LogInformation("Deleted {Count} finished outbox email(s) older than {Days} days.", deleted, settings.Outbox.RetentionDays);
    }

    private static string Truncate(string value) =>
        value.Length <= EmailOutboxMessage.LastErrorMaxLength ? value : value[..EmailOutboxMessage.LastErrorMaxLength];
}
