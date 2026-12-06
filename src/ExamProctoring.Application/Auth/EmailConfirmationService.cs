using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Notifications;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Auth;

// POST /api/auth/confirm-email (anonymous, the token from the emailed link).
public sealed record ConfirmEmailRequest(string? Token)
{
    public override string ToString() => "ConfirmEmailRequest { }";
}

public sealed class ConfirmEmailRequestValidator : AbstractValidator<ConfirmEmailRequest>
{
    private const int MaxTokenLength = 200;

    public ConfirmEmailRequestValidator()
    {
        RuleFor(r => r.Token)
            .Must(token => !string.IsNullOrWhiteSpace(token)).WithMessage("The confirmation token is required.")
            .Must(token => token is null || token.Length <= MaxTokenLength).WithMessage("The confirmation token is invalid.");
    }
}

// Email confirmation for self-registered students (Phase 11, U-9). Sign-up queues a single-use, time-limited link;
// opening it sets EmailConfirmed. A per-course import links a self-registered account to its Academic ID only when the
// university email is confirmed (U-8), so an account created with someone else's university email cannot be linked.
// Same rules as activation links: only the token's SHA-256 is stored, a newer link cancels older ones, and the token is
// never returned by the API or logged. Confirming does not sign anyone in and does not change sessions.
public sealed class EmailConfirmationService(
    IAppDbContext db,
    IValidator<ConfirmEmailRequest> validator,
    IEmailQueue emailQueue,
    IOptions<AccountActivationOptions> options,
    IOptions<PasswordResetOptions> linkOptions,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<EmailConfirmationService> logger)
{
    // Creates a confirmation token and queues its email, without saving: the caller saves both with its own change.
    // Uses the activation link lifetime and hourly limit (AccountActivation section). Returns null, with nothing added,
    // when the account already had that many links in the last hour.
    internal async Task<DateTimeOffset?> QueueAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var settings = options.Value;
        var recent = await db.EmailConfirmationTokens.CountAsync(t => t.UserId == user.Id && t.CreatedAt > now.AddHours(-1), cancellationToken);
        if (recent >= settings.MaxEmailsPerHour)
            return null;

        await db.EmailConfirmationTokens.Where(t => t.UserId == user.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);

        var token = TokenHashing.NewToken();
        var expiresAt = now.AddHours(settings.TokenHours);
        db.EmailConfirmationTokens.Add(new EmailConfirmationToken
        {
            UserId = user.Id,
            TokenHash = TokenHashing.Sha256Hex(token),
            CreatedAt = now,
            ExpiresAt = expiresAt,
        });

        var link = $"{linkOptions.Value.FrontendBaseUrl.TrimEnd('/')}/confirm-email?token={Uri.EscapeDataString(token)}";
        emailQueue.Enqueue(EmailTemplates.EmailConfirmation(user.Email!, user.FullName, link, settings.TokenHours, expiresAt));
        return expiresAt;
    }

    // POST /api/auth/confirm-email/resend (signed in). 409 when the email is already confirmed, 429 over the hourly limit.
    public async Task<Result<bool>> ResendAsync(CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == currentUser.UserId, cancellationToken);
        if (user is null)
            return Failed(ErrorCodes.TokenInvalid, "A valid access token is required.");
        if (user.EmailConfirmed)
            return Failed(ErrorCodes.EmailAlreadyConfirmed, "This email address is already confirmed.");

        var expiresAt = await QueueAsync(user, cancellationToken);
        if (expiresAt is null)
            return Failed(ErrorCodes.EmailConfirmationLimit, "Too many confirmation emails were requested. Try again later.");

        await db.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    // POST /api/auth/confirm-email. Uses up the link and confirms the email of the account it was sent to, provided the
    // account still has that email. A link for an already confirmed account succeeds without changing anything else.
    public async Task<Result<bool>> ConfirmAsync(ConfirmEmailRequest request, CancellationToken cancellationToken)
    {
        var errors = (await validator.ValidateAsync(request, cancellationToken)).Errors
            .GroupBy(e => e.PropertyName).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        if (errors.Count > 0)
            return Failed(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);

        var now = clock.UtcNow;
        var hash = TokenHashing.Sha256Hex(request.Token!.Trim());
        var stored = await db.EmailConfirmationTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (stored is null || stored.UsedAt is not null)
            return Invalid();
        if (stored.ExpiresAt <= now)
            return Failed(ErrorCodes.EmailConfirmationTokenExpired, "This confirmation link has expired. Sign in and ask for a new one.");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Single use: of two requests with the same token exactly one marks it used.
        var claimed = await db.EmailConfirmationTokens
            .Where(t => t.Id == stored.Id && t.UsedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        // A link sent before an Admin changed the email was cancelled with that change, so it cannot confirm the new
        // address. A new concurrency stamp keeps Identity's own updates of the row consistent.
        var confirmed = await db.Users
            .Where(u => u.Id == stored.UserId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.EmailConfirmed, true)
                .SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()), cancellationToken);
        if (confirmed == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Invalid();
        }

        db.AuditLog.Add(new AuditLogEntry
        {
            ActorId = stored.UserId, Action = AuditActions.ConfirmEmail, TargetType = "account", TargetId = stored.UserId.ToString(), OccurredAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Account {UserId} confirmed its email.", stored.UserId);
        return Result<bool>.Success(true);
    }

    // Cancels every unused confirmation link of the account (used when its email changes), without saving.
    internal Task CancelLinksAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.EmailConfirmationTokens.Where(t => t.UserId == userId && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);

    private static Result<bool> Invalid() =>
        Failed(ErrorCodes.EmailConfirmationTokenInvalid, "This confirmation link is invalid or has already been used.");

    private static Result<bool> Failed(string code, string message, IReadOnlyDictionary<string, string[]>? fieldErrors = null) =>
        Result<bool>.Failure(new AppError(code, message, fieldErrors));
}
