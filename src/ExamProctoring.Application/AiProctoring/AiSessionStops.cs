using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Proctoring;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.AiProctoring;

// A stop of the attempt's AI monitoring, sent by the background job (AiProctoringJobs) with retries, so submitting or
// closing an attempt never waits for the AI service. Requesting it again keeps the first reason.
public static class AiSessionStops
{
    public const string ExamSubmitted = "exam submitted";
    public const string TimeUp = "time is up";
    public const string WarningLimitReached = "warning limit reached";
    public const string AttemptClosed = "attempt closed";

    public static Task<int> RequestForAttemptAsync(IAppDbContext db, Guid attemptId, string reason, DateTimeOffset now, CancellationToken ct) =>
        db.AiSessions
            .Where(s => s.AttemptId == attemptId && s.Kind == AiSessionKind.Monitoring && s.Status == AiSessionStatus.Active && s.StopRequestedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.StopRequestedAt, now).SetProperty(x => x.StopReason, reason), ct);
}
