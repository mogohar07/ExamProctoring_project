using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Identity;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Identity;

// Sprint 2 face registration: a student's reference face, used by the pre-exam identity check.
//
// The photo is checked by the AI service (exactly one live face of usable quality) before it is stored; nothing is
// stored when the service is disabled, unreachable or rejects the photo. Stored photos are encrypted (Data Protection)
// in the private identity-document folder, under a random key. A student registers once; changing the face is an admin
// action (replace or delete), so a student cannot swap in someone else's face before an exam. Every admin action and
// every registration is audited; photos and scores are never logged.
public sealed class FaceRegistrationService(
    IAppDbContext db,
    IFaceVerificationService faces,
    ISecretProtector protector,
    IIdentityDocumentStore store,
    AuditTrail audit,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<FaceRegistrationService> logger)
{
    // GET /api/me/face
    public async Task<Result<FaceRegistrationResponse>> GetMineAsync(CancellationToken ct)
    {
        var registration = await db.FaceRegistrations.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == currentUser.UserId, ct);
        return Result<FaceRegistrationResponse>.Success(new FaceRegistrationResponse(registration is not null, registration?.RegisteredAt, faces.IsEnabled));
    }

    // POST /api/me/face (multipart: photo). Only when the student has no registered face yet.
    public async Task<Result<FaceRegistrationResponse>> RegisterMineAsync(UploadedFile? photo, CancellationToken ct)
    {
        if (await db.FaceRegistrations.AnyAsync(f => f.UserId == currentUser.UserId, ct))
            return Result<FaceRegistrationResponse>.Failure(new AppError(ErrorCodes.FaceAlreadyRegistered,
                "Your face is already registered. Ask an administrator if it must be changed."));

        return await RegisterAsync(currentUser.UserId, photo, replace: false, ct);
    }

    // GET /api/admin/accounts/{id}/face
    public async Task<Result<FaceRegistrationResponse>> GetForStudentAsync(string accountId, CancellationToken ct)
    {
        if (await StudentIdAsync(accountId, ct) is not { } studentId)
            return Result<FaceRegistrationResponse>.Failure(AccountNotFound());

        var registration = await db.FaceRegistrations.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == studentId, ct);
        return Result<FaceRegistrationResponse>.Success(Describe(registration));
    }

    // POST /api/admin/accounts/{id}/face (multipart: photo). Registers or replaces the student's face.
    public async Task<Result<FaceRegistrationResponse>> RegisterForStudentAsync(string accountId, UploadedFile? photo, CancellationToken ct)
    {
        if (await StudentIdAsync(accountId, ct) is not { } studentId)
            return Result<FaceRegistrationResponse>.Failure(AccountNotFound());

        return await RegisterAsync(studentId, photo, replace: true, ct);
    }

    // DELETE /api/admin/accounts/{id}/face. The student can then register again.
    public async Task<Result<bool>> DeleteForStudentAsync(string accountId, CancellationToken ct)
    {
        if (await StudentIdAsync(accountId, ct) is not { } studentId)
            return Result<bool>.Failure(AccountNotFound());

        var registration = await db.FaceRegistrations.SingleOrDefaultAsync(f => f.UserId == studentId, ct);
        if (registration is null)
            return Result<bool>.Failure(FaceNotFound());

        db.FaceRegistrations.Remove(registration);
        await audit.WriteAsync(AuditActions.DeleteFace, "account", studentId.ToString(), null, ct);
        await DeleteFileAsync(registration.StorageKey);
        logger.LogInformation("Admin {AdminId} removed the registered face of student {StudentId}.", currentUser.UserId, studentId);
        return Result<bool>.Success(true);
    }

    // GET /api/admin/accounts/{id}/face/image: the decrypted reference photo, so an admin can compare it with the
    // student's identity document. Audited.
    public async Task<Result<IdentityDocumentImage>> GetImageForStudentAsync(string accountId, CancellationToken ct)
    {
        if (await StudentIdAsync(accountId, ct) is not { } studentId)
            return Result<IdentityDocumentImage>.Failure(FaceNotFound());

        var registration = await db.FaceRegistrations.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == studentId, ct);
        if (registration is null)
            return Result<IdentityDocumentImage>.Failure(FaceNotFound());
        var stored = await store.ReadAsync(registration.StorageKey, ct);
        if (stored is null)
        {
            logger.LogError("The registered face {RegistrationId} has no stored photo.", registration.Id);
            return Result<IdentityDocumentImage>.Failure(FaceNotFound());
        }

        await audit.WriteAsync(AuditActions.ViewFaceImage, "account", studentId.ToString(), null, ct);
        return Result<IdentityDocumentImage>.Success(new IdentityDocumentImage(protector.Unprotect(stored), registration.ContentType));
    }

    private async Task<Result<FaceRegistrationResponse>> RegisterAsync(Guid studentId, UploadedFile? photo, bool replace, CancellationToken ct)
    {
        if (FacePhoto.Problem(photo) is { } invalid)
            return Result<FaceRegistrationResponse>.Failure(invalid);
        if (!faces.IsEnabled)
            return Result<FaceRegistrationResponse>.Failure(NotConfigured());

        var contentType = FacePhoto.Detect(photo!.Content)!;
        FaceAnalysis analysis;
        try
        {
            analysis = await faces.AnalyzeAsync(new FaceImage(contentType, photo.Content), ct);
        }
        catch (FaceServiceUnavailableException exception)
        {
            logger.LogWarning("Face registration for student {StudentId} failed: the AI service is unavailable ({Reason}).", studentId, exception.Message);
            return Result<FaceRegistrationResponse>.Failure(Unavailable());
        }

        if (!analysis.Accepted)
        {
            logger.LogInformation("Face registration for student {StudentId} was not accepted ({Problems}).", studentId, string.Join(",", analysis.Problems));
            return Result<FaceRegistrationResponse>.Failure(new AppError(ErrorCodes.FaceNotAccepted,
                "The photo was not accepted. Take a new photo: one face, looking at the camera, in good light.",
                new Dictionary<string, string[]> { ["photo"] = [.. analysis.Problems] }));
        }

        var now = clock.UtcNow;
        var key = Guid.NewGuid().ToString("N");
        await store.SaveAsync(key, protector.Protect(photo.Content), ct);
        string? replacedKey = null;
        var registration = new FaceRegistration
        {
            UserId = studentId,
            StorageKey = key,
            ContentType = contentType,
            SizeBytes = photo.Content.Length,
            RegisteredAt = now,
            RegisteredById = currentUser.UserId,
            QualityScore = analysis.QualityScore,
            LivenessScore = analysis.LivenessScore,
            Model = analysis.Model is { Length: > 100 } model ? model[..100] : analysis.Model,
        };

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (await db.FaceRegistrations.SingleOrDefaultAsync(f => f.UserId == studentId, ct) is { } existing)
            {
                if (!replace)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    await DeleteFileAsync(key);
                    return Result<FaceRegistrationResponse>.Failure(new AppError(ErrorCodes.FaceAlreadyRegistered,
                        "Your face is already registered. Ask an administrator if it must be changed."));
                }

                replacedKey = existing.StorageKey;
                db.FaceRegistrations.Remove(existing);
                await db.SaveChangesAsync(ct);
            }

            db.FaceRegistrations.Add(registration);
            await audit.WriteAsync(AuditActions.RegisterFace, "account", studentId.ToString(),
                $"self={(studentId == currentUser.UserId).ToString().ToLowerInvariant()};replaced={(replacedKey is not null).ToString().ToLowerInvariant()}", ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException) when (!replace)
        {
            // A concurrent registration of the same student won the unique index.
            await transaction.RollbackAsync(CancellationToken.None);
            await DeleteFileAsync(key);
            return Result<FaceRegistrationResponse>.Failure(new AppError(ErrorCodes.FaceAlreadyRegistered,
                "Your face is already registered. Ask an administrator if it must be changed."));
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await DeleteFileAsync(key);
            throw;
        }

        if (replacedKey is not null)
            await DeleteFileAsync(replacedKey);
        logger.LogInformation("Face registered for student {StudentId} by {ActorId}.", studentId, currentUser.UserId);
        return Result<FaceRegistrationResponse>.Success(studentId == currentUser.UserId
            ? new FaceRegistrationResponse(true, now, true)
            : Describe(registration));
    }

    private FaceRegistrationResponse Describe(FaceRegistration? registration) =>
        new(registration is not null, registration?.RegisteredAt, faces.IsEnabled)
        {
            RegisteredBySelf = registration is null ? null : registration.RegisteredById == registration.UserId,
            QualityScore = registration?.QualityScore,
            LivenessScore = registration?.LivenessScore,
            Model = registration?.Model,
        };

    // The id of a Student account (admins manage students' faces only), or null.
    private async Task<Guid?> StudentIdAsync(string accountId, CancellationToken ct)
    {
        if (!Guid.TryParse(accountId, out var id))
            return null;
        var isStudent = await (from userRole in db.UserRoles
                               join role in db.Roles on userRole.RoleId equals role.Id
                               where userRole.UserId == id && role.Name == RoleNames.Student
                               select userRole).AnyAsync(ct);
        return isStudent ? id : null;
    }

    private async Task DeleteFileAsync(string key)
    {
        try
        {
            await store.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "A face photo file could not be deleted.");
        }
    }

    internal static AppError NotConfigured() =>
        new(ErrorCodes.AiNotConfigured, "Face verification is not configured on this server.");

    internal static AppError Unavailable() =>
        new(ErrorCodes.AiServiceUnavailable, "The face verification service is not available. Try again in a moment.");

    private static AppError AccountNotFound() => new(ErrorCodes.AccountNotFound, "The account was not found.");

    private static AppError FaceNotFound() => new(ErrorCodes.FaceNotFound, "No face is registered for this student.");
}
