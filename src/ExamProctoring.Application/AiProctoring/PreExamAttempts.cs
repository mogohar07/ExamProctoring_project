using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Settings;
using ExamProctoring.Domain.Proctoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.AiProctoring;

// How many attempts a student has at the live face check of one exam: the Admin's setting (GET /api/admin/settings).
// The AI service has its own fixed rule, 3 attempts and then "blocked" until a proctor reset, which it does not let
// anyone configure. So this backend counts and applies the limit from outside: a session is stopped as soon as the limit
// is reached, and one that the AI blocked earlier than that is given its next 3 attempts with the AI's own proctor
// reset. A pass on an attempt over the limit does not count either (AiIngestService.ApplyPreExamFinalAsync), so nothing
// depends on how quickly a session is read.
public sealed class PreExamAttempts(IAppDbContext db, IAiProctoringClient client, SystemSettingsService settings, ILogger<PreExamAttempts> logger)
{
    public const string StopReason = "every verification attempt was used";

    // The live status of a session that used its 3 attempts and waits for a proctor reset.
    private const string AiBlocked = "blocked";

    public Task<int> LimitAsync(CancellationToken ct) => settings.FaceVerificationMaxAttemptsAsync(ct);

    // The attempts used in every session of this student and exam since the last pass or staff reset, so that opening the
    // page again does not give new ones.
    public async Task<int> UsedAsync(Guid studentId, Guid examId, Guid? exceptId, CancellationToken ct)
    {
        var sessions = await db.AiSessions.AsNoTracking()
            .Where(s => s.StudentId == studentId && s.ExamId == examId && s.Kind == AiSessionKind.PreExam && s.Id != exceptId)
            .OrderByDescending(s => s.CreatedAt).Select(s => new { s.Status, s.ResetAt, s.Attempts }).ToListAsync(ct);
        return sessions.TakeWhile(s => s.Status != AiSessionStatus.Passed && s.ResetAt is null).Sum(s => s.Attempts ?? 0);
    }

    // GET /sessions/{id} of an active session, with the limit applied: the state has a final result once the session is
    // over. A monitoring session has no attempts and is only read.
    public async Task<AiSessionState> ReadAsync(AiSession session, CancellationToken ct)
    {
        var state = await client.GetSessionAsync(session.InstanceUrl, session.SessionId, ct);
        if (session.Kind != AiSessionKind.PreExam || state.Final is not null)
            return state;
        try
        {
            return await ApplyLimitAsync(session, state, ct);
        }
        catch (AiServiceException exception) when (exception.Code == AiErrorCodes.SessionFinished)
        {
            // It ended between the two calls.
            return await client.GetSessionAsync(session.InstanceUrl, session.SessionId, ct);
        }
    }

    private async Task<AiSessionState> ApplyLimitAsync(AiSession session, AiSessionState state, CancellationToken ct)
    {
        var limit = await LimitAsync(ct);
        var earlier = await UsedAsync(session.StudentId, session.ExamId, session.Id, ct);
        var used = session.AttemptsBeforeReset + (state.LastAttempt ?? 0);

        // After a reset the AI service still reports the old "blocked, attempt 3" until the next frame arrives. Only its
        // answer to a reset tells the two apart, so a session that was reset before is always asked.
        if (state.LastStatus == AiBlocked && (earlier + used < limit || session.AttemptsBeforeReset > 0))
        {
            state = state with { LastStatus = "in_progress" };
            if (!await client.ProctorResetAsync(session.InstanceUrl, session.SessionId, ct))
            {
                session.AttemptsBeforeReset = await db.AiSessions.Where(s => s.Id == session.Id).Select(s => s.AttemptsBeforeReset).SingleAsync(ct);
                return state;
            }
            // Counted even when the caller went away: the AI service has already started again from 0.
            session.AttemptsBeforeReset = used;
            await db.AiSessions.Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AttemptsBeforeReset, used), CancellationToken.None);
            logger.LogInformation("Pre-exam session {SessionId} may go on: {Used} of {Limit} attempts used.", session.SessionId, earlier + used, limit);
        }

        if (session.Attempts != used)
        {
            session.Attempts = used;
            await db.AiSessions.Where(s => s.Id == session.Id && s.Status == AiSessionStatus.Active)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Attempts, used), ct);
        }
        return earlier + used >= limit
            ? state with { Final = await client.StopAsync(session.InstanceUrl, session.SessionId, StopReason, ct) }
            : state;
    }
}
