using ExamProctoring.Domain.Notifications;

namespace ExamProctoring.Application.Abstractions;

// An email to one recipient. The body may contain a one-time link, so ToString never shows it. Kind is an EmailKinds
// value; after ExpiresAt the email is no longer worth sending (for example an expired reset link) and is skipped.
public sealed record EmailMessage(
    string To, string Subject, string TextBody, string? HtmlBody = null, string Kind = EmailKinds.General, DateTimeOffset? ExpiresAt = null)
{
    public override string ToString() => $"EmailMessage {{ Kind = {Kind}, Subject = {Subject} }}";
}

// Queues an email for delivery in the background, so a request never waits for the mail server and the response time
// does not reveal whether an email was sent (forgot password). The email is written to the database outbox and is saved
// by the caller's next SaveChangesAsync, in the same transaction as the change that caused it: call Enqueue before
// saving. Delivery failures are retried and logged, never thrown to the caller.
public interface IEmailQueue
{
    void Enqueue(EmailMessage message);
}

// Delivers one email (SMTP, or a pickup directory in development). Called by the outbox worker only.
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
