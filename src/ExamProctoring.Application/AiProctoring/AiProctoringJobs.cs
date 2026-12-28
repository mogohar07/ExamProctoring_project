using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Proctoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.AiProctoring;

// The background work of the AI integration (run by AiProctoringWorker every few seconds):
// 1. stops: sends the requested POST /stop-monitoring (submitted, time up, warning limit) and stores the final result;
// 2. evidence: copies each warning's screenshot at once and its video when written (409 video_not_ready is retried
//    every few seconds for about 2 minutes) into the private, encrypted store: the AI keeps them about an hour only;
// 3. reconciliation: reads every active session about once a minute, stores the warnings a webhook missed, applies a
//    final result, and marks a session the AI service no longer knows (404, it restarted) as lost and alerts a proctor.
public sealed class AiProctoringJobs(
    IAppDbContext db,
    IAiProctoringClient client,
    AiIngestService ingest,
    PreExamAttempts preExamAttempts,
    ISecretProtector protector,
    IIdentityDocumentStore store,
    IOptions<AiProctoringOptions> options,
    IClock clock,
    ILogger<AiProctoringJobs> logger)
{
    private const int BatchSize = 20;

    private const int DeliveryRetentionDays = 30;

    private AiProctoringOptions Options => options.Value;

    public async Task RunAsync(CancellationToken ct)
    {
        if (!client.IsEnabled)
            return;
        await RunStopsAsync(ct);
        await RunEvidenceAsync(ct);
        await ReconcileAsync(ct);
    }

    public async Task<int> RunStopsAsync(CancellationToken ct)
    {
        var due = await db.AiSessions
            .Where(s => s.Kind == AiSessionKind.Monitoring && s.Status == AiSessionStatus.Active && s.StopRequestedAt != null)
            .OrderBy(s => s.StopRequestedAt).Take(BatchSize).ToListAsync(ct);
        foreach (var session in due)
        {
            try
            {
                var final = await client.StopAsync(session.InstanceUrl, session.SessionId, session.StopReason ?? AiSessionStops.AttemptClosed, ct);
                await ingest.ApplyMonitoringFinalAsync(session, final, ct);
            }
            catch (AiServiceException exception) when (exception.Status == 404)
            {
                await ingest.MarkLostAsync(session, "the AI service no longer knew the session when it was stopped", ct);
            }
            catch (AiServiceException exception)
            {
                logger.LogWarning("Stopping AI session {SessionId} failed ({Code}); it is retried.", session.SessionId, exception.Code);
                if (clock.UtcNow - session.StopRequestedAt!.Value > TimeSpan.FromMinutes(Options.StopGiveUpMinutes))
                    await ingest.MarkLostAsync(session, "the AI service could not be reached to stop the session", ct);
            }
        }
        return due.Count;
    }

    public async Task<int> RunEvidenceAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var due = await (from f in db.AiEvidenceFiles
                         join s in db.AiSessions on f.AiSessionId equals s.Id
                         where f.Status == AiEvidenceStatus.Pending && f.NextAttemptAt <= now
                         orderby f.NextAttemptAt
                         select new { File = f, s.InstanceUrl, s.SessionId }).Take(BatchSize).ToListAsync(ct);
        foreach (var item in due)
        {
            var file = item.File;
            file.Tries++;
            try
            {
                var download = await client.DownloadEvidenceAsync(item.InstanceUrl, item.SessionId, file.ViolationId, file.Kind, ct);
                switch (download.Outcome)
                {
                    case AiEvidenceOutcome.Saved when download.Content is { Length: > 0 } content:
                        var key = Guid.NewGuid().ToString("N");
                        await store.SaveAsync(key, protector.Protect(content), ct);
                        file.StorageKey = key;
                        file.ContentType = download.ContentType;
                        file.SizeBytes = content.Length;
                        file.Status = AiEvidenceStatus.Saved;
                        file.SavedAt = clock.UtcNow;
                        file.LastError = null;
                        break;
                    case AiEvidenceOutcome.NotReady when AiResults.NextEvidenceAttempt(file.Kind, download.Outcome, file.QueuedAt, clock.UtcNow, Options) is { } next:
                        file.NextAttemptAt = next;
                        break;
                    case AiEvidenceOutcome.NotReady:
                        Fail(file, "The video was not ready in time.");
                        break;
                    default:
                        Fail(file, "The AI service has no such file.");
                        break;
                }
            }
            catch (AiServiceException exception)
            {
                // Unreachable: try again a little later while the AI may still have the file (about an hour).
                if (clock.UtcNow - file.QueuedAt > TimeSpan.FromMinutes(55))
                    Fail(file, $"The AI service could not be reached ({exception.Code}).");
                else
                    file.NextAttemptAt = clock.UtcNow.AddSeconds(Math.Max(10, Options.VideoRetrySeconds * 2));
            }
            await db.SaveChangesAsync(ct);
        }
        return due.Count;
    }

    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        var before = clock.UtcNow.AddSeconds(-Options.ReconcileIntervalSeconds);
        var due = await db.AiSessions
            .Where(s => s.Status == AiSessionStatus.Active && (s.LastCheckedAt ?? s.CreatedAt) <= before)
            .OrderBy(s => s.LastCheckedAt ?? s.CreatedAt).Take(BatchSize).ToListAsync(ct);
        foreach (var session in due)
        {
            await db.AiSessions.Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastCheckedAt, clock.UtcNow), ct);
            await ReconcileOneAsync(session, ct);
        }
        // A delivery is retried within seconds, so old ids are no longer needed.
        if (due.Count > 0)
        {
            var expired = clock.UtcNow.AddDays(-DeliveryRetentionDays);
            await db.AiWebhookDeliveries.Where(d => d.ReceivedAt < expired).ExecuteDeleteAsync(ct);
        }
        return due.Count;
    }

    // Also used right after a session stops (RunStopsAsync applies the final result, which lists every warning).
    public async Task ReconcileOneAsync(AiSession session, CancellationToken ct)
    {
        try
        {
            var state = await preExamAttempts.ReadAsync(session, ct);
            if (session.Kind == AiSessionKind.Monitoring)
            {
                foreach (var violation in await client.ViolationsAsync(session.InstanceUrl, session.SessionId, ct))
                    await ingest.IngestViolationAsync(session, violation, ct);
            }

            if (state.Final is { } final)
            {
                if (session.Kind == AiSessionKind.PreExam)
                    await ingest.ApplyPreExamFinalAsync(session, final, ct);
                else
                    await ingest.ApplyMonitoringFinalAsync(session, final, ct);
            }
            else if (session.Kind == AiSessionKind.Monitoring && session.StopRequestedAt is null && session.AttemptId is { } attemptId
                && !await db.ExamAttempts.AnyAsync(a => a.Id == attemptId && a.Status == AttemptStatus.InProgress, ct))
            {
                // The attempt closed by another path: the monitoring must stop too.
                await AiSessionStops.RequestForAttemptAsync(db, attemptId, AiSessionStops.AttemptClosed, clock.UtcNow, ct);
            }
        }
        catch (AiServiceException exception) when (exception.Status == 404)
        {
            await ingest.MarkLostAsync(session, "the AI service no longer knows the session (it may have restarted)", ct);
        }
        catch (AiServiceException exception)
        {
            logger.LogWarning("AI session {SessionId} could not be reconciled ({Code}); it is retried.", session.SessionId, exception.Code);
        }
    }

    private static void Fail(AiEvidenceFile file, string reason)
    {
        file.Status = AiEvidenceStatus.Failed;
        file.LastError = reason.Length <= AiEvidenceFile.ErrorMaxLength ? reason : reason[..AiEvidenceFile.ErrorMaxLength];
    }
}
