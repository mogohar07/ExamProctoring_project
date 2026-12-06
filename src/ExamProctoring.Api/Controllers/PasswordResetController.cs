using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.Controllers;

// Password recovery by email, account activation (TL-A) and email confirmation (U-9). Every endpoint is rate limited per
// IP and anonymous, except resending a confirmation email, which needs the signed-in account.
[ApiController]
[Route("api/auth")]
public sealed class PasswordResetController(
    PasswordResetService passwordResetService, AccountActivationService activationService, EmailConfirmationService emailConfirmations) : ControllerBase
{
    private const long MaxBodyBytes = 16 * 1024;

    // Always 200 with the same message, whether or not the email belongs to an account, so the response never reveals
    // which emails are registered. The email (if any) is sent in the background.
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType<ForgotPasswordResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await passwordResetService.RequestResetAsync(request, cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Sets a new password with the token from the email. The token works once; every session of the account ends.
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await passwordResetService.ResetAsync(request, cancellationToken);

        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    // TL-A (Phase 10): an instructor chooses their first password with the token from the activation email. The account
    // becomes Active; the instructor then signs in normally. The token works once. 400 activation_token_invalid or
    // activation_token_expired; 400 validation_failed for a password that breaks the policy.
    [HttpPost("activate")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> Activate(ActivateAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await activationService.ActivateAsync(request, cancellationToken);

        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    // U-9 (Phase 11): confirms a self-registered student's email with the token from the confirmation email. 204, or 400
    // email_confirmation_token_invalid / email_confirmation_token_expired. Does not sign anyone in.
    [HttpPost("confirm-email")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest request, CancellationToken cancellationToken)
    {
        var result = await emailConfirmations.ConfirmAsync(request, cancellationToken);

        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    // U-9: emails a new confirmation link to the signed-in account (older links stop working). 204; 409
    // email_already_confirmed; 429 email_confirmation_limit after AccountActivation:MaxEmailsPerHour links in an hour.
    [HttpPost("confirm-email/resend")]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> ResendConfirmation(CancellationToken cancellationToken)
    {
        var result = await emailConfirmations.ResendAsync(cancellationToken);

        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }
}
