using System.Globalization;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Settings;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.Settings;

public sealed record UpdateSystemSettingsRequest(int? FaceVerificationMaxAttempts);

// UpdatedAt and UpdatedByName are null until an Admin changes a setting for the first time.
public sealed record SystemSettingsResponse(
    int FaceVerificationMaxAttempts,
    int FaceVerificationMaxAttemptsMinimum,
    int FaceVerificationMaxAttemptsMaximum,
    int FaceVerificationMaxAttemptsDefault,
    DateTimeOffset? UpdatedAt,
    string? UpdatedByName);

public sealed class UpdateSystemSettingsRequestValidator : AbstractValidator<UpdateSystemSettingsRequest>
{
    public UpdateSystemSettingsRequestValidator()
    {
        const string message = "The number of face verification attempts must be from 1 to 10.";
        RuleFor(r => r.FaceVerificationMaxAttempts).NotNull().WithMessage(message)
            .InclusiveBetween(SystemSettingsService.MinFaceVerificationAttempts, SystemSettingsService.MaxFaceVerificationAttempts).WithMessage(message);
    }
}

// The settings an Admin changes from the dashboard. Read from the database each time, so a change applies at once.
public sealed class SystemSettingsService(
    IAppDbContext db, IValidator<UpdateSystemSettingsRequest> validator, AuditTrail audit, IClock clock, ICurrentUser currentUser)
{
    public const int MinFaceVerificationAttempts = 1;
    public const int MaxFaceVerificationAttempts = 10;
    public const int DefaultFaceVerificationAttempts = 3;

    // A missing or unreadable value means the default, never "no limit".
    public async Task<int> FaceVerificationMaxAttemptsAsync(CancellationToken ct) =>
        Attempts(await db.SystemSettings.AsNoTracking()
            .Where(s => s.Key == SystemSettingKeys.FaceVerificationMaxAttempts).Select(s => s.Value).SingleOrDefaultAsync(ct));

    public async Task<SystemSettingsResponse> GetAsync(CancellationToken ct)
    {
        var row = await (from s in db.SystemSettings.AsNoTracking()
                         join u in db.Users.AsNoTracking() on s.UpdatedById equals u.Id
                         where s.Key == SystemSettingKeys.FaceVerificationMaxAttempts
                         select new { s.Value, s.UpdatedAt, u.FullName }).SingleOrDefaultAsync(ct);
        return new SystemSettingsResponse(Attempts(row?.Value), MinFaceVerificationAttempts, MaxFaceVerificationAttempts,
            DefaultFaceVerificationAttempts, row?.UpdatedAt, row?.FullName);
    }

    // Saving the value it already has changes nothing and is not audited.
    public async Task<Result<SystemSettingsResponse>> UpdateAsync(UpdateSystemSettingsRequest request, CancellationToken ct)
    {
        var errors = (await validator.ValidateAsync(request, ct)).Errors
            .GroupBy(e => e.PropertyName).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        if (errors.Count > 0)
            return Result<SystemSettingsResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var attempts = request.FaceVerificationMaxAttempts!.Value;
        var row = await db.SystemSettings.SingleOrDefaultAsync(s => s.Key == SystemSettingKeys.FaceVerificationMaxAttempts, ct);
        var before = Attempts(row?.Value);
        if (before != attempts)
        {
            if (row is null)
                db.SystemSettings.Add(row = new SystemSetting { Key = SystemSettingKeys.FaceVerificationMaxAttempts });
            row.Value = attempts.ToString(CultureInfo.InvariantCulture);
            row.UpdatedAt = clock.UtcNow;
            row.UpdatedById = currentUser.UserId;
            await audit.WriteAsync(AuditActions.UpdateSettings, "system_setting", SystemSettingKeys.FaceVerificationMaxAttempts,
                $"from={before};to={attempts}", ct);
        }
        return Result<SystemSettingsResponse>.Success(await GetAsync(ct));
    }

    private static int Attempts(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var attempts)
            && attempts is >= MinFaceVerificationAttempts and <= MaxFaceVerificationAttempts
                ? attempts
                : DefaultFaceVerificationAttempts;
}
