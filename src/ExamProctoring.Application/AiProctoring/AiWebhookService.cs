using System.Text.Json;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Proctoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.AiProctoring;

// POST /api/ai/events: the AI service's webhook. The signature is checked on the raw bytes before anything is parsed; a
// repeated delivery_id is ignored; the work is short (database rows), and evidence downloads are left to the background
// job. The AI retries a failed delivery only twice, so the reconciliation job also reads every active session.
public sealed class AiWebhookService(
    IAppDbContext db,
    IAiProctoringClient client,
    AiIngestService ingest,
    IOptions<AiProctoringOptions> options,
    IClock clock,
    ILogger<AiWebhookService> logger)
{
    public const string Violation = "violation";
    public const string PreExamCompleted = "pre_exam.completed";
    public const string PreExamProctorReset = "pre_exam.proctor_reset";
    public const string ExamTerminated = "exam.terminated";
    public const string SessionStopped = "session.stopped";
    public const string ConnectionLost = "session.connection_lost";

    public async Task<AiWebhookOutcome> ReceiveAsync(byte[] body, string? signature, CancellationToken ct)
    {
        if (!client.IsEnabled)
            return AiWebhookOutcome.NotConfigured;
        if (!AiWebhookSignature.IsValid(body, signature, options.Value.WebhookSecret))
        {
            logger.LogWarning("An AI webhook with a missing or invalid signature was refused.");
            return AiWebhookOutcome.InvalidSignature;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return AiWebhookOutcome.BadRequest;
        }

        using (document)
        {
            var root = document.RootElement;
            var name = AiResults.Text(root, "event");
            var deliveryId = AiResults.Text(root, "delivery_id");
            if (name is not { Length: > 0 and <= AiWebhookDelivery.EventMaxLength } || !AiIds.IsValid(deliveryId)
                || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return AiWebhookOutcome.BadRequest;

            var sessionId = AiResults.Text(data, "session_id");
            var delivery = new AiWebhookDelivery
            {
                DeliveryId = deliveryId!,
                Event = name,
                SessionId = AiIds.IsValid(sessionId) ? sessionId : null,
                ReceivedAt = clock.UtcNow,
            };
            db.AiWebhookDeliveries.Add(delivery);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.AiWebhookDeliveries.Entry(delivery).State = EntityState.Detached;
                logger.LogInformation("AI webhook delivery {DeliveryId} ({Event}) was already received.", deliveryId, name);
                return AiWebhookOutcome.Duplicate;
            }

            try
            {
                return await DispatchAsync(name, sessionId, data, ct);
            }
            catch
            {
                // Not handled: forget the delivery so that the AI's retry is processed.
                await db.AiWebhookDeliveries.Where(d => d.DeliveryId == delivery.DeliveryId).ExecuteDeleteAsync(CancellationToken.None);
                throw;
            }
        }
    }

    private async Task<AiWebhookOutcome> DispatchAsync(string name, string? sessionId, JsonElement data, CancellationToken ct)
    {
        var session = AiIds.IsValid(sessionId) ? await db.AiSessions.SingleOrDefaultAsync(s => s.SessionId == sessionId, ct) : null;
        if (session is null
            || (AiResults.Text(data, "student_id") is { } student && student != AiIds.For(session.StudentId))
            || (AiResults.Text(data, "exam_id") is { } exam && exam != AiIds.For(session.ExamId)))
        {
            logger.LogWarning("AI webhook {Event} for an unknown session was ignored.", name);
            return AiWebhookOutcome.Ignored;
        }

        switch (name)
        {
            case Violation:
                await ingest.IngestViolationAsync(session, data, ct);
                return AiWebhookOutcome.Accepted;
            case PreExamCompleted:
                await ingest.ApplyPreExamFinalAsync(session, data, ct);
                return AiWebhookOutcome.Accepted;
            case ExamTerminated:
            case SessionStopped:
                await ingest.ApplyMonitoringFinalAsync(session, data, ct);
                return AiWebhookOutcome.Accepted;
            case ConnectionLost:
                await ingest.ConnectionLostAsync(session, ct);
                return AiWebhookOutcome.Accepted;
            case PreExamProctorReset:
                logger.LogInformation("The AI service reset pre-exam session {SessionId}.", session.SessionId);
                return AiWebhookOutcome.Accepted;
            default:
                logger.LogInformation("AI webhook {Event} is not used by this backend.", name);
                return AiWebhookOutcome.Ignored;
        }
    }
}
