using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Notifications;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Auth;

// Password recovery by email. The reset token is random, single use and short-lived; only its hash is stored and it is
// never returned by the API or logged. The forgot-password answer never reveals whether an email has an account.
public sealed class PasswordResetService(
    UserManager<ApplicationUser> userManager,
    IAppDbContext db,
    IValidator<ForgotPasswordRequest> forgotValidator,
    IValidator<ResetPasswordRequest> resetValidator,
    AccountSessions sessions,
    IEmailQueue emailQueue,
    IOptions<PasswordResetOptions> options,
    IClock clock,
    ILogger<PasswordResetService> logger)
{
    // POST /api/auth/forgot-password. Always the same answer for a well-formed email. The email is queued, so the
    // response time is the same whether or not a message is sent.
    public async Task<Result<ForgotPasswordResponse>> RequestResetAsync(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        var errors = (await forgotValidator.ValidateAsync(request, cancellationToken)).Errors
            .GroupBy(e => e.PropertyName).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        if (errors.Count > 0)
            return Result<ForgotPasswordResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var generic = Result<ForgotPasswordResponse>.Success(new ForgotPasswordResponse(ForgotPasswordResponse.Generic));
        var user = await userManager.FindByEmailAsync(request.Email!.Trim());
        if (user is null || user.AccountStatus != AccountStatus.Active)
            return generic;

        if (await QueueResetLinkAsync(user, sentByAdmin: false, cancellationToken) is null)
        {
            logger.LogInformation("Password reset for account {UserId} not sent: hourly limit reached.", user.Id);
            return generic;
        }

        // The token and its email (outbox) are saved together.
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Password reset email queued for account {UserId}.", user.Id);
        return generic;
    }

    // Creates a reset token for an Active account and queues its email in the outbox, without saving: the caller saves
    // both in one SaveChangesAsync. Returns when the link expires, or null, with nothing added, when the account already
    // had PasswordReset:MaxRequestsPerHour links in the last hour (the owner's requests and an Admin's count together).
    internal async Task<DateTimeOffset?> QueueResetLinkAsync(ApplicationUser user, bool sentByAdmin, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var settings = options.Value;
        var recent = await db.PasswordResetTokens.CountAsync(t => t.UserId == user.Id && t.CreatedAt > now.AddHours(-1), cancellationToken);
        if (recent >= settings.MaxRequestsPerHour)
            return null;

        var token = TokenHashing.NewToken();
        var expiresAt = now.AddMinutes(settings.TokenMinutes);
        db.PasswordResetTokens.Add(new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = TokenHashing.Sha256Hex(token),
            CreatedAt = now,
            ExpiresAt = expiresAt,
        });

        var link = $"{settings.FrontendBaseUrl.TrimEnd('/')}/reset-password?token={Uri.EscapeDataString(token)}";
        emailQueue.Enqueue(EmailTemplates.PasswordReset(user.Email!, user.FullName, link, settings.TokenMinutes, expiresAt, sentByAdmin));
        return expiresAt;
    }

    // POST /api/auth/reset-password. Sets the new password, uses up every outstanding reset token of the account, clears
    // a forced password change and a lockout, and ends every session (new security stamp).
    public async Task<Result<bool>> ResetAsync(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var errors = (await resetValidator.ValidateAsync(request, cancellationToken)).Errors
            .GroupBy(e => e.PropertyName).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        if (errors.Count > 0)
            return Failed(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);

        var now = clock.UtcNow;
        var hash = TokenHashing.Sha256Hex(request.Token!.Trim());
        var stored = await db.PasswordResetTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (stored is null || stored.UsedAt is not null)
            return Invalid();
        if (stored.ExpiresAt <= now)
            return Failed(ErrorCodes.ResetTokenExpired, "This reset link has expired. Request a new one.");

        // Not tracked: the copy that is changed is read again under the account lock below.
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == stored.UserId, cancellationToken);
        if (account is null || account.AccountStatus != AccountStatus.Active)
            return Invalid();

        var policyErrors = new List<string>();
        foreach (var validator in userManager.PasswordValidators)
            policyErrors.AddRange((await validator.ValidateAsync(userManager, account, request.NewPassword!)).Errors.Select(e => e.Description));
        if (policyErrors.Count > 0)
            return Failed(ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { [nameof(ResetPasswordRequest.NewPassword)] = [.. policyErrors] });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await sessions.LockAccountAsync(account.Id, cancellationToken))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        // Single use: of two requests with the same token exactly one marks it used.
        var claimed = await db.PasswordResetTokens
            .Where(t => t.Id == stored.Id && t.UsedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        await db.PasswordResetTokens.Where(t => t.UserId == account.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);

        // Read under the lock so Identity's concurrency check passes.
        var user = await userManager.FindByIdAsync(account.Id.ToString())
            ?? throw new InvalidOperationException($"User {account.Id} disappeared while its row was locked.");
        if (user.AccountStatus != AccountStatus.Active)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        user.PasswordHash = userManager.PasswordHasher.HashPassword(user, request.NewPassword!);
        user.MustChangePassword = false;
        user.UsesInitialPassword = false;
        user.TemporaryPasswordExpiresAt = null;
        user.PasswordChangedAt = now;
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        var updated = await userManager.UpdateSecurityStampAsync(user);
        if (!updated.Succeeded)
            throw new InvalidOperationException($"Could not update the account: {string.Join(", ", updated.Errors.Select(e => e.Code))}");

        await sessions.RevokeAllForUserAsync(user.Id, RefreshTokenRevocationReasons.PasswordReset, now, cancellationToken);
        db.AuditLog.Add(new AuditLogEntry
        {
            ActorId = user.Id, Action = AuditActions.PasswordReset, TargetType = "account", TargetId = user.Id.ToString(), OccurredAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Password of account {UserId} was reset with an emailed link.", user.Id);
        return Result<bool>.Success(true);
    }

    private static Result<bool> Invalid() =>
        Failed(ErrorCodes.ResetTokenInvalid, "This reset link is invalid or has already been used. Request a new one.");

    private static Result<bool> Failed(string code, string message, IReadOnlyDictionary<string, string[]>? fieldErrors = null) =>
        Result<bool>.Failure(new AppError(code, message, fieldErrors));
}
