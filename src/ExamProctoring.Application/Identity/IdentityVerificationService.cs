using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Identity;

// Sprint 2 pre-exam identity check, for exams with RequireIdentityVerification. The student sends a live photo from the
// exam website; the AI service compares it with the registered face and checks liveness (anti-spoofing). Every
// completed check is stored with its scores and thresholds (the live photo is not kept). A passed check lets the student
// start the exam for VerificationValidMinutes. When the service is disabled or fails, nothing passes: the student cannot
// start an exam that requires the check.
public sealed class IdentityVerificationService(
    IAppDbContext db,
    StudentExamService studentExams,
    IFaceVerificationService faces,
    AiProctoring.IAiProctoringClient aiProctoring,
    ISecretProtector protector,
    IIdentityDocumentStore store,
    IOptions<FaceVerificationOptions> options,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<IdentityVerificationService> logger)
{
    // POST /api/exams/{id}/identity-verification (multipart: photo)
    public async Task<Result<IdentityVerificationResponse>> VerifyAsync(string examId, UploadedFile? photo, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || await studentExams.Visible(me).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) is not { } exam)
            return Failure(new AppError(ErrorCodes.ExamNotFound, "The exam was not found."));
        if (!studentExams.RequiresIdentityCheck(exam))
            return Failure(new AppError(ErrorCodes.IdentityVerificationNotRequired, "This exam does not require identity verification."));

        // With AI proctoring on, identity is checked from the live camera stream (anti-spoofing, a head turn and the face),
        // never from one photo: a printed photo must not pass.
        if (aiProctoring.IsEnabled)
            return Failure(new AppError(ErrorCodes.PreExamRequired,
                "This server checks identity with the live camera. Start it with POST /api/exams/{id}/pre-exam."));

        var now = clock.UtcNow;
        var valid = TimeSpan.FromMinutes(options.Value.VerificationValidMinutes);
        if (now >= exam.EndsAt)
            return Failure(new AppError(ErrorCodes.ExamNotAvailable, "The exam has ended."));
        if (exam.StartsAt - now > valid)
            return Failure(new AppError(ErrorCodes.ExamNotAvailable,
                $"Identity verification opens {options.Value.VerificationValidMinutes} minutes before the exam starts."));
        if (await db.ExamAttempts.AnyAsync(a => a.ExamId == id && a.StudentId == me && a.Status != AttemptStatus.InProgress, ct))
            return Failure(new AppError(ErrorCodes.ExamNotAvailable, "You have already submitted this exam."));

        if (FacePhoto.Problem(photo) is { } invalid)
            return Failure(invalid);
        if (!faces.IsEnabled)
            return Failure(FaceRegistrationService.NotConfigured());

        var registration = await db.FaceRegistrations.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == me, ct);
        if (registration is null)
            return Failure(new AppError(ErrorCodes.FaceNotRegistered, "Register your identity first: upload your Academic ID card (POST /api/me/identity-card)."));

        var since = now.AddHours(-1);
        if (await db.IdentityVerifications.CountAsync(v => v.StudentId == me && v.ExamId == id && v.CheckedAt > since, ct) >= options.Value.MaxChecksPerHour)
            return Failure(new AppError(ErrorCodes.IdentityVerificationLimit,
                "Too many identity checks for this exam. Wait a while, or ask the exam supervisor for help."));

        var stored = await store.ReadAsync(registration.StorageKey, ct);
        if (stored is null)
        {
            logger.LogError("The registered face {RegistrationId} has no stored photo.", registration.Id);
            return Failure(new AppError(ErrorCodes.FaceNotRegistered, "Your registered face is missing. Ask an administrator to register it again."));
        }

        FaceComparison comparison;
        try
        {
            comparison = await faces.VerifyAsync(
                new FaceImage(registration.ContentType, protector.Unprotect(stored)),
                new FaceImage(FacePhoto.Detect(photo!.Content)!, photo.Content), ct);
        }
        catch (FaceServiceUnavailableException exception)
        {
            logger.LogWarning("Identity check of student {StudentId} for exam {ExamId} failed: the AI service is unavailable ({Reason}).",
                me, id, exception.Message);
            return Failure(FaceRegistrationService.Unavailable());
        }

        var verification = new IdentityVerification
        {
            ExamId = id,
            StudentId = me,
            CheckedAt = now,
            Verified = comparison.Verified,
            Problems = comparison.Problems.Count == 0 ? null : Truncate(string.Join(",", comparison.Problems), 500),
            FaceCount = comparison.FaceCount,
            MatchDistance = comparison.MatchDistance,
            MatchThreshold = comparison.MatchThreshold,
            LivenessScore = comparison.LivenessScore,
            LivenessThreshold = comparison.LivenessThreshold,
            Model = comparison.MatchModel is null ? null : Truncate(comparison.MatchModel, 100),
            ExpiresAt = comparison.Verified ? now + valid : null,
        };
        db.IdentityVerifications.Add(verification);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Identity check of student {StudentId} for exam {ExamId}: verified={Verified} ({Problems}).",
            me, id, comparison.Verified, verification.Problems ?? "none");
        return Result<IdentityVerificationResponse>.Success(
            new IdentityVerificationResponse(comparison.Verified, comparison.Problems, now, verification.ExpiresAt));
    }

    // Whether the student holds a passed, unexpired check for the exam (AttemptService.StartAsync).
    public Task<bool> HasValidVerificationAsync(Guid examId, Guid studentId, DateTimeOffset now, CancellationToken ct) =>
        db.IdentityVerifications.AnyAsync(v => v.ExamId == examId && v.StudentId == studentId && v.Verified && v.ExpiresAt > now, ct);

    // The end of the student's latest passed check, when still valid (exam details).
    public Task<DateTimeOffset?> VerifiedUntilAsync(Guid examId, Guid studentId, DateTimeOffset now, CancellationToken ct) =>
        db.IdentityVerifications
            .Where(v => v.ExamId == examId && v.StudentId == studentId && v.Verified && v.ExpiresAt > now)
            .MaxAsync(v => v.ExpiresAt, ct);

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    private static Result<IdentityVerificationResponse> Failure(AppError error) => Result<IdentityVerificationResponse>.Failure(error);
}
