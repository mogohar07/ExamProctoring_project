using System.Collections.Concurrent;
using ExamProctoring.Application.Abstractions;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Stands in for the mail server when the outbox processor runs in tests: records what was sent, or fails on purpose.
public sealed class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    // While set, every send throws this exception (a mail server that is down).
    public Exception? FailWith { get; set; }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (FailWith is { } failure)
            throw failure;
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public IReadOnlyList<EmailMessage> SentTo(string email) =>
        [.. _sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase))];
}
