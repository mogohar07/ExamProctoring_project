using System.Collections.Concurrent;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Infrastructure.Email;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Keeps queued emails in memory so tests can read the reset link; nothing is sent.
public sealed class CapturingEmailQueue : IEmailQueue
{
    private readonly ConcurrentQueue<EmailMessage> _messages = new();

    public void Enqueue(EmailMessage message) => _messages.Enqueue(message);

    public IReadOnlyList<EmailMessage> To(string email) =>
        [.. _messages.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase))];
}

// The test host's email queue: every email goes to the real database outbox (as in production, saved with the caller's
// changes) and is also captured, so tests can read the link. The outbox worker does not run in the test host, so nothing
// is sent; EmailOutboxTests run the outbox processor themselves.
public sealed class CapturingOutboxEmailQueue(CapturingEmailQueue capture, OutboxEmailQueue outbox) : IEmailQueue
{
    public void Enqueue(EmailMessage message)
    {
        outbox.Enqueue(message);
        capture.Enqueue(message);
    }
}
