using System.Text.Json;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;

namespace ExamProctoring.Infrastructure.Email;

// Writes each email to the database outbox (EmailOutbox). The row is saved by the caller's next SaveChangesAsync, in the
// caller's transaction, and EmailOutboxWorker delivers it. Nothing is sent from the request itself.
public sealed class OutboxEmailQueue(AppDbContext db, EmailBodyProtector protector, IClock clock) : IEmailQueue
{
    public void Enqueue(EmailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var now = clock.UtcNow;
        db.EmailOutbox.Add(new EmailOutboxMessage
        {
            Id = Guid.NewGuid(),
            Kind = Truncate(message.Kind, EmailOutboxMessage.KindMaxLength),
            ToAddress = message.To,
            Subject = Truncate(message.Subject, EmailOutboxMessage.SubjectMaxLength),
            ProtectedBody = protector.Protect(message.TextBody, message.HtmlBody),
            Status = EmailOutboxStatus.Pending,
            CreatedAt = now,
            NextAttemptAt = now,
            ExpiresAt = message.ExpiresAt,
        });
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

// Encrypts outbox bodies (they can hold one-time links) with Data Protection, under a purpose of their own.
public sealed class EmailBodyProtector(IDataProtectionProvider provider)
{
    public const string Purpose = "Examora.EmailOutbox.v1";

    private readonly IDataProtector protector = provider.CreateProtector(Purpose);

    public string Protect(string textBody, string? htmlBody) =>
        protector.Protect(JsonSerializer.Serialize(new StoredBody(textBody, htmlBody)));

    // Throws CryptographicException when the key ring no longer has the key (for example a lost keys folder).
    public (string TextBody, string? HtmlBody) Unprotect(string protectedBody)
    {
        var body = JsonSerializer.Deserialize<StoredBody>(protector.Unprotect(protectedBody))
            ?? throw new InvalidDataException("The stored email body is empty.");
        return (body.Text, body.Html);
    }

    private sealed record StoredBody(string Text, string? Html);
}
