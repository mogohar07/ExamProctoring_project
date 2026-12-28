using System.Globalization;
using System.Text.Json;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Identity;
using ExamProctoring.Application.Proctoring;
using ExamProctoring.Domain.Identity;
using ExamProctoring.Domain.Proctoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.AiProctoring;

// Applies what the AI service reports, from whichever path it arrives (webhook, the student's status request, the
// reconciliation job, a stop's final result). Every step is idempotent: a session's final result is applied once, a
// warning is stored once per (session, violation id) and its evidence is queued once per kind. The decisions are this
// backend's: a pre-exam passes only when the final result says so for the session's own student and exam.
public sealed class AiIngestService(
    IAppDbContext db,
    ProctoringService proctoring,
    PreExamAttempts preExamAttempts,
    Notifications.NotificationService notifications,
    IOptions<AiProctoringOptions> options,
    IOptions<FaceVerificationOptions> faceOptions,
    IClock clock,
    ILogger<AiIngestService> logger)
{
    public const string PreExamModel = "Examora AI pre-exam (MiniFASNet + head turn + ArcFace)";

    private AiProctoringOptions Options => options.Value;

    // pre_exam.completed, or a finished session read from GET /sessions/{id}.
    public async Task ApplyPreExamFinalAsync(AiSession session, JsonElement final, CancellationToken ct)
    {
        if (session.Kind != AiSessionKind.PreExam)
            return;
        var now = clock.UtcNow;
        var attempts = AiResults.Attempts(final) ?? session.Attempts;
        var used = await preExamAttempts.UsedAsync(session.StudentId, session.ExamId, session.Id, ct) + (attempts ?? 0);
        var status = AiResults.PreExamOutcome(
            AiResults.IsPassedPreExam(final, AiIds.For(session.StudentId), AiIds.For(session.ExamId)), used, await preExamAttempts.LimitAsync(ct));
        var passed = status == AiSessionStatus.Passed;
        var json = final.GetRawText();

        // The result can arrive twice at the same moment (the webhook and the student's page). The second one waits for the
        // first and then returns what it stored, with its identity check.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var applied = await db.AiSessions.Where(s => s.Id == session.Id && s.Status == AiSessionStatus.Active)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.FinishedAt, now)
                .SetProperty(x => x.ClientTokenProtected, (string?)null)
                .SetProperty(x => x.FinalResult, json)
                .SetProperty(x => x.Attempts, attempts), ct) > 0;
        if (!applied)
        {
            var stored = await db.AiSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id, ct);
            (session.Status, session.FinishedAt, session.FinalResult, session.Attempts, session.ResetAt, session.ResetById) =
                (stored.Status, stored.FinishedAt, stored.FinalResult, stored.Attempts, stored.ResetAt, stored.ResetById);
            return;
        }
        session.Status = status;
        session.FinishedAt = now;
        session.FinalResult = json;
        session.Attempts = attempts;

        // The same audit record as every identity check: a passed one lets the student start for VerificationValidMinutes.
        db.IdentityVerifications.Add(new IdentityVerification
        {
            ExamId = session.ExamId,
            StudentId = session.StudentId,
            CheckedAt = now,
            Verified = passed,
            Problems = passed ? null : status == AiSessionStatus.Blocked ? "ai_pre_exam_blocked" : "ai_pre_exam_failed",
            FaceCount = passed ? 1 : null,
            MatchDistance = AiResults.IdentityDistance(final),
            Model = PreExamModel,
            ExpiresAt = passed ? now.AddMinutes(faceOptions.Value.VerificationValidMinutes) : null,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Pre-exam session {SessionId} of student {StudentId} for exam {ExamId}: {Status} (attempts {Attempts}, {Used} in all).",
            session.SessionId, session.StudentId, session.ExamId, status, attempts, used);
    }

    // session.stopped, exam.terminated, a stop's answer or a finished session read by the job. The warnings in the final
    // result are stored first (a webhook may have been missed), then the termination is applied.
    public async Task ApplyMonitoringFinalAsync(AiSession session, JsonElement final, CancellationToken ct)
    {
        if (session.Kind != AiSessionKind.Monitoring)
            return;
        if (final.TryGetProperty("violations", out var violations) && violations.ValueKind == JsonValueKind.Array)
        {
            foreach (var violation in violations.EnumerateArray())
                await IngestViolationAsync(session, violation, ct);
        }

        var now = clock.UtcNow;
        var status = AiResults.MonitoringStatus(final);
        var json = final.GetRawText();
        var applied = await db.AiSessions.Where(s => s.Id == session.Id && s.Status == AiSessionStatus.Active)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.FinishedAt, now)
                .SetProperty(x => x.ClientTokenProtected, (string?)null)
                .SetProperty(x => x.FinalResult, json), ct) > 0;
        if (!applied)
            return;
        session.Status = status;
        session.FinishedAt = now;
        session.FinalResult = json;
        logger.LogInformation("Monitoring session {SessionId} of attempt {AttemptId}: {Status}.", session.SessionId, session.AttemptId, status);
        if (status == AiSessionStatus.Terminated && session.AttemptId is { } attemptId)
            await proctoring.TerminateByAiAsync(attemptId, ct);
    }

    // One warning object (webhook "violation", GET /sessions/{id}/violations or a final result's list). Returns whether it
    // was new. Its screenshot and video are queued for copying.
    public async Task<bool> IngestViolationAsync(AiSession session, JsonElement violation, CancellationToken ct)
    {
        if (session.Kind != AiSessionKind.Monitoring || session.AttemptId is not { } attemptId || violation.ValueKind != JsonValueKind.Object)
            return false;
        var violationId = AiResults.Text(violation, "violation_id");
        if (!AiIds.IsValid(violationId) || violationId!.Length > AiEvidenceFile.ViolationIdMaxLength
            || !SameSession(session, violation))
        {
            logger.LogWarning("A warning of AI session {SessionId} was ignored: its ids do not match the session.", session.SessionId);
            return false;
        }

        var score = AiResults.Decimal(violation, "score");
        var recorded = await proctoring.RecordAiWarningAsync(new AiWarningInput(
            attemptId,
            session.Id,
            violationId,
            AiResults.EventTypeFor(AiResults.Text(violation, "violation_type")),
            AiResults.Text(violation, "event_type"),
            AiResults.Number(violation, "warning_number"),
            AiResults.Text(violation, "details"),
            score is >= 0m and <= 1m ? Math.Round(score.Value, 3, MidpointRounding.AwayFromZero) : null,
            OccurredAt(AiResults.Text(violation, "timestamp"))), ct);
        if (recorded.EventId is not { } eventId)
            return false;

        await QueueEvidenceAsync(session, eventId, violationId,
            AiResults.Flag(violation, "has_screenshot") == true, AiResults.Flag(violation, "has_video") == true, ct);
        if (violation.TryGetProperty("evidence_status", out var evidence) && AiResults.Text(evidence, "video_status") == "failed")
        {
            // The AI service could not write the clip: stop waiting for it.
            await db.AiEvidenceFiles
                .Where(f => f.ProctoringEventId == eventId && f.Kind == AiEvidenceKind.Video && f.Status == AiEvidenceStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, AiEvidenceStatus.Failed)
                    .SetProperty(f => f.LastError, "The AI service could not write the video."), ct);
        }

        if (!recorded.Duplicate)
            logger.LogInformation("AI warning {ViolationId} of session {SessionId} stored for attempt {AttemptId}.", violationId, session.SessionId, attemptId);
        return !recorded.Duplicate;
    }

    // The AI service no longer knows an active session (404: it restarted, or the result expired before it was read).
    public async Task MarkLostAsync(AiSession session, string reason, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var applied = await db.AiSessions.Where(s => s.Id == session.Id && s.Status == AiSessionStatus.Active)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, AiSessionStatus.Lost)
                .SetProperty(x => x.FinishedAt, now)
                .SetProperty(x => x.ClientTokenProtected, (string?)null)
                .SetProperty(x => x.StopReason, x => x.StopReason ?? Truncate(reason, AiSession.ReasonMaxLength)), ct) > 0;
        if (!applied)
            return;
        session.Status = AiSessionStatus.Lost;
        logger.LogWarning("AI session {SessionId} ({Kind}) was lost: {Reason}.", session.SessionId, session.Kind, reason);
        if (session.Kind == AiSessionKind.Monitoring && session.AttemptId is { } attemptId)
            await AlertMonitoringLostAsync(attemptId, $"Exam monitoring lost: {reason}.", ct);
    }

    // session.connection_lost: the student's camera stream stopped and did not come back within the AI's grace period.
    public async Task ConnectionLostAsync(AiSession session, CancellationToken ct)
    {
        if (session.Kind == AiSessionKind.Monitoring && session.AttemptId is { } attemptId)
            await AlertMonitoringLostAsync(attemptId, "The exam camera stream was lost and did not reconnect.", ct);
    }

    private async Task AlertMonitoringLostAsync(Guid attemptId, string details, CancellationToken ct)
    {
        // Only while the attempt is open: a camera that stops after the exam ended is no incident.
        if (await proctoring.RecordServerEventAsync(attemptId, ProctoringEventType.CameraOrMicLost, details, ct))
            await notifications.AiMonitoringLostAsync(attemptId);
    }

    private async Task QueueEvidenceAsync(AiSession session, Guid eventId, string violationId, bool screenshot, bool video, CancellationToken ct)
    {
        var wanted = new List<AiEvidenceKind>();
        if (screenshot) wanted.Add(AiEvidenceKind.Screenshot);
        if (video) wanted.Add(AiEvidenceKind.Video);
        if (wanted.Count == 0)
            return;
        var existing = await db.AiEvidenceFiles.AsNoTracking().Where(f => f.ProctoringEventId == eventId).Select(f => f.Kind).ToListAsync(ct);
        var now = clock.UtcNow;
        var added = wanted.Except(existing).Select(kind => new AiEvidenceFile
        {
            ProctoringEventId = eventId,
            AiSessionId = session.Id,
            ViolationId = violationId,
            Kind = kind,
            QueuedAt = now,
            // The clip is written about 7 s after the warning: the first try waits a little.
            NextAttemptAt = kind == AiEvidenceKind.Video ? now.AddSeconds(Options.VideoRetrySeconds) : now,
        }).ToList();
        if (added.Count == 0)
            return;
        db.AiEvidenceFiles.AddRange(added);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Queued at the same moment by another path: the unique (event, kind) index keeps one.
            foreach (var file in added)
                db.AiEvidenceFiles.Entry(file).State = EntityState.Detached;
        }
    }

    private static bool SameSession(AiSession session, JsonElement data) =>
        (AiResults.Text(data, "session_id") is not { } sessionId || sessionId == session.SessionId)
        && (AiResults.Text(data, "student_id") is not { } studentId || studentId == AiIds.For(session.StudentId))
        && (AiResults.Text(data, "exam_id") is not { } examId || examId == AiIds.For(session.ExamId));

    // The AI's timestamps have no time zone unless it says so; only an explicit offset is kept (ReceivedAt is the server's).
    private static DateTimeOffset? OccurredAt(string? value) =>
        value is { Length: > 19 } && (value.EndsWith('Z') || value[19..].Contains('+') || value[19..].Contains('-'))
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at
            : null;

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}
