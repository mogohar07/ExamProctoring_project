using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts;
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

// Account activation: instructors (Phase 10, TL-A) and, when configured, imported students (Phase 11). An Admin creates the instructor in PendingActivation, with no password; a
// random, single-use, time-limited link is emailed through the outbox; the instructor opens it and chooses a password,
// which makes the account Active. Only the token's hash is stored, and the token is never returned by the API or logged.
public sealed class AccountActivationService(
    UserManager<ApplicationUser> userManager,
    IAppDbContext db,
    IValidator<ActivateAccountRequest> activateValidator,
    AccountSessions sessions,
    IEmailQueue emailQueue,
    IOptions<AccountActivationOptions> options,
    IOptions<PasswordResetOptions> linkOptions,
    IClock clock,
    ILogger<AccountActivationService> logger)
{
    // Creates an activation token for a pending account and queues its email in the outbox, without saving: the caller
    // saves both with its own change. Earlier unused links of the account are cancelled, so only the newest link works.
    // Returns when the link expires, or null, with nothing added, when the account already had
    // AccountActivation:MaxEmailsPerHour links in the last hour.
    // Students (Phase 11, StudentAccounts:InitialPassword = ActivationLink) get the same link with the student wording.
    internal async Task<DateTimeOffset?> QueueActivationLinkAsync(ApplicationUser user, CancellationToken cancellationToken, bool forStudent = false)
    {
        var now = clock.UtcNow;
        var settings = options.Value;
        var recent = await db.AccountActivationTokens.CountAsync(t => t.UserId == user.Id && t.CreatedAt > now.AddHours(-1), cancellationToken);
        if (recent >= settings.MaxEmailsPerHour)
            return null;

        await db.AccountActivationTokens.Where(t => t.UserId == user.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);

        var token = TokenHashing.NewToken();
        var expiresAt = now.AddHours(settings.TokenHours);
        db.AccountActivationTokens.Add(new AccountActivationToken
        {
            UserId = user.Id,
            TokenHash = TokenHashing.Sha256Hex(token),
            CreatedAt = now,
            ExpiresAt = expiresAt,
        });

        var link = $"{linkOptions.Value.FrontendBaseUrl.TrimEnd('/')}/activate-account?token={Uri.EscapeDataString(token)}";
        emailQueue.Enqueue(forStudent
            ? EmailTemplates.StudentActivation(user.Email!, user.FullName, link, settings.TokenHours, expiresAt)
            : EmailTemplates.InstructorActivation(user.Email!, user.FullName, link, settings.TokenHours, expiresAt));
        return expiresAt;
    }

    // Cancels every unused link of the account (deactivation), without saving.
    internal Task CancelLinksAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.AccountActivationTokens.Where(t => t.UserId == userId && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);

    // POST /api/auth/activate. Sets the first password under the full password policy, makes the account Active,
    // confirms its email (the link proved the owner reads it) and uses up every link of the account. It does not sign
    // the instructor in: they log in with the new password.
    public async Task<Result<bool>> ActivateAsync(ActivateAccountRequest request, CancellationToken cancellationToken)
    {
        var errors = (await activateValidator.ValidateAsync(request, cancellationToken)).Errors
            .GroupBy(e => e.PropertyName).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        if (errors.Count > 0)
            return Failed(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);

        var now = clock.UtcNow;
        var hash = TokenHashing.Sha256Hex(request.Token!.Trim());
        var stored = await db.AccountActivationTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (stored is null || stored.UsedAt is not null)
            return Invalid();
        if (stored.ExpiresAt <= now)
            return Failed(ErrorCodes.ActivationTokenExpired, "This activation link has expired. Ask your administrator to send a new one.");

        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == stored.UserId, cancellationToken);
        if (account is null || account.AccountStatus != AccountStatus.PendingActivation)
            return Invalid();

        var policyErrors = new List<string>();
        foreach (var validator in userManager.PasswordValidators)
            policyErrors.AddRange((await validator.ValidateAsync(userManager, account, request.NewPassword!)).Errors.Select(e => e.Description));
        if (policyErrors.Count > 0)
            return Failed(ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { [nameof(ActivateAccountRequest.NewPassword)] = [.. policyErrors] });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await sessions.LockAccountAsync(account.Id, cancellationToken))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        // Single use: of two requests with the same token exactly one marks it used.
        var claimed = await db.AccountActivationTokens
            .Where(t => t.Id == stored.Id && t.UsedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        await CancelLinksAsync(account.Id, now, cancellationToken);

        // Read under the lock so Identity's concurrency check passes, and the status is still pending.
        var user = await userManager.FindByIdAsync(account.Id.ToString())
            ?? throw new InvalidOperationException($"User {account.Id} disappeared while its row was locked.");
        if (user.AccountStatus != AccountStatus.PendingActivation)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        user.PasswordHash = userManager.PasswordHasher.HashPassword(user, request.NewPassword!);
        user.AccountStatus = AccountStatus.Active;
        user.EmailConfirmed = true;
        user.MustChangePassword = false;
        user.UsesInitialPassword = false;
        user.TemporaryPasswordExpiresAt = null;
        user.PasswordChangedAt = now;
        user.StatusChangedAt = now;
        user.StatusChangedById = user.Id;
        user.StatusReason = null;
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        var updated = await userManager.UpdateSecurityStampAsync(user);
        if (!updated.Succeeded)
            throw new InvalidOperationException($"Could not update the account: {string.Join(", ", updated.Errors.Select(e => e.Code))}");

        db.AuditLog.Add(new AuditLogEntry
        {
            ActorId = user.Id, Action = AuditActions.ActivateAccount, TargetType = "account", TargetId = user.Id.ToString(), OccurredAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Account {UserId} was activated with an emailed link.", user.Id);
        return Result<bool>.Success(true);
    }

    private static Result<bool> Invalid() =>
        Failed(ErrorCodes.ActivationTokenInvalid,
            "This activation link is invalid or has already been used. Ask your administrator to send a new one.");

    private static Result<bool> Failed(string code, string message, IReadOnlyDictionary<string, string[]>? fieldErrors = null) =>
        Result<bool>.Failure(new AppError(code, message, fieldErrors));
}
