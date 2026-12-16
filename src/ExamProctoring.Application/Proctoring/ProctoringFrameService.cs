using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Identity;
using ExamProctoring.Domain.Attempts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Proctoring;

// POST /api/attempts/{id}/frames (website only): one webcam frame during the exam. The AI service reports faces, a
// phone and the gaze; ProctoringFrameState turns several frames into incidents, which are recorded like the browser's
// events (warning count, termination at the exam's limit, instructor review). Once in every IdentityCheckMinutes, at a
// random moment, the frame is also compared with the student's registered Academic ID photo. The frame is not stored.
// When the AI service fails nothing is recorded against the student.
public sealed class ProctoringFrameService(
    IAppDbContext db,
    IProctoringFrameAnalyzer analyzer,
    IFaceVerificationService faces,
    ProctoringService proctoring,
    ProctoringFrameStateStore states,
    ISecretProtector protector,
    IIdentityDocumentStore store,
    IOptions<ProctoringFrameOptions> options,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<ProctoringFrameService> logger)
{
    private ProctoringFrameOptions Options => options.Value;

    public async Task<Result<ProctoringFrameResponse>> AnalyzeAsync(string attemptId, UploadedFile? frame, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(attemptId, out var id)
            || await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.StudentId == me, ct) is not { } attempt)
            return Failure(new AppError(ErrorCodes.AttemptNotFound, "The attempt was not found."));
        var now = clock.UtcNow;
        if (attempt.Status != AttemptStatus.InProgress || now > attempt.Deadline)
            return Failure(new AppError(ErrorCodes.AttemptClosed, "The attempt is closed: it was submitted or its time is over."));
        if (FacePhoto.Problem(frame) is { } invalid)
            return Failure(invalid);
        if (!Options.Enabled || !analyzer.IsEnabled)
            return Failure(new AppError(ErrorCodes.AiNotConfigured, "Exam monitoring with the AI service is not configured on this server."));

        var state = states.Get(attempt.Id, attempt.StartedAt, now);
        GazeBaseline? baseline;
        bool tooSoon;
        lock (state)
        {
            tooSoon = state.LastFrameAt is { } last && now - last < TimeSpan.FromSeconds(Options.MinIntervalSeconds);
            if (!tooSoon)
                state.LastFrameAt = now;
            baseline = state.Baseline;
        }

        if (tooSoon)
            return await ResponseAsync(attempt.Id, false, [], null, ct);

        var image = new FaceImage(FacePhoto.Detect(frame!.Content)!, frame.Content);
        FrameAnalysis analysis;
        try
        {
            analysis = await analyzer.AnalyzeFrameAsync(image, baseline, ct);
        }
        catch (FaceServiceUnavailableException exception)
        {
            logger.LogWarning("Frame of attempt {AttemptId} not analysed: the AI service is unavailable ({Reason}).", attempt.Id, exception.Message);
            return Failure(new AppError(ErrorCodes.AiServiceUnavailable, "The exam monitoring service is not available. The exam continues."));
        }

        List<FrameIncident> incidents;
        bool identityDue;
        lock (state)
        {
            incidents = [.. state.Apply(analysis, now, Options)];
            identityDue = faces.IsEnabled && analysis.FaceCount == 1 && state.IdentityCheckDue(now, Random.Shared.NextDouble(), Options);
        }

        if (identityDue && await CheckIdentityAsync(attempt, image, state, now, ct) is { } mismatch)
            incidents.Add(mismatch);

        ProctoringStateResponse? current = null;
        var recorded = new List<string>();
        foreach (var incident in incidents)
        {
            var result = await proctoring.RecordDetectedAsync(attempt, incident.Type, incident.Details, incident.Confidence, ct);
            if (!result.IsSuccess)
                break;                          // the attempt closed meanwhile
            current = result.Value;
            recorded.Add(incident.Type.ToString());
            logger.LogInformation("Attempt {AttemptId}: {Incident} from exam monitoring.", attempt.Id, incident.Type);
            if (current!.Terminated)
                break;
        }

        return await ResponseAsync(attempt.Id, true, recorded, current, ct);
    }

    private async Task<Result<ProctoringFrameResponse>> ResponseAsync(
        Guid attemptId, bool analyzed, IReadOnlyList<string> incidents, ProctoringStateResponse? current, CancellationToken ct) =>
        Result<ProctoringFrameResponse>.Success(new ProctoringFrameResponse(analyzed, incidents, Options.FrameIntervalSeconds,
            current ?? (await proctoring.CurrentStateAsync(attemptId, ct)).Value!));

    // Compares the frame with the registered Academic ID photo. Returns IdentityMismatch once it is confirmed.
    private async Task<FrameIncident?> CheckIdentityAsync(ExamAttempt attempt, FaceImage frame, ProctoringFrameState state, DateTimeOffset now, CancellationToken ct)
    {
        var registration = await db.FaceRegistrations.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == attempt.StudentId, ct);
        var stored = registration is null ? null : await store.ReadAsync(registration.StorageKey, ct);
        FaceComparison comparison;
        try
        {
            if (registration is null || stored is null)
                comparison = new FaceComparison(false, 1, [FaceProblems.ReferenceUnusable], null, null, null, null, null);
            else
                comparison = await faces.VerifyAsync(new FaceImage(registration.ContentType, protector.Unprotect(stored)), frame, ct);
        }
        catch (FaceServiceUnavailableException exception)
        {
            logger.LogWarning("Identity check of attempt {AttemptId} skipped: the AI service is unavailable ({Reason}).", attempt.Id, exception.Message);
            comparison = new FaceComparison(false, 1, [], null, null, null, null, null);
        }

        lock (state)
            return state.ApplyIdentity(comparison, now, Random.Shared.NextDouble(), Options);
    }

    private static Result<ProctoringFrameResponse> Failure(AppError error) => Result<ProctoringFrameResponse>.Failure(error);
}
