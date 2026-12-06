using FluentValidation;

namespace ExamProctoring.Application.Auth;

// POST /api/auth/forgot-password.
public sealed record ForgotPasswordRequest(string? Email);

// POST /api/auth/reset-password. The token comes from the emailed link.
public sealed record ResetPasswordRequest(string? Token, string? NewPassword, string? ConfirmPassword)
{
    public override string ToString() => "ResetPasswordRequest { }";
}

// The same generic answer whether or not the email belongs to an account.
public sealed record ForgotPasswordResponse(string Message)
{
    public const string Generic = "If an account exists for this email, password reset instructions have been sent.";
}

public sealed class ForgotPasswordRequestValidator : AbstractValidator<ForgotPasswordRequest>
{
    public ForgotPasswordRequestValidator()
    {
        RuleFor(r => r.Email).ValidEmail();
    }
}

// The password policy itself is checked by PasswordResetService with Identity's configured validators.
public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    // A reset token is 43 Base64Url characters; anything far longer is not a token.
    private const int MaxTokenLength = 200;

    public ResetPasswordRequestValidator()
    {
        RuleFor(r => r.Token)
            .Must(token => !string.IsNullOrWhiteSpace(token)).WithMessage("The reset token is required.")
            .Must(token => token is null || token.Length <= MaxTokenLength).WithMessage("The reset token is invalid.");

        RuleFor(r => r.NewPassword)
            .NotEmpty().WithMessage("New password is required.");

        RuleFor(r => r.ConfirmPassword)
            .NotEmpty().WithMessage("Please confirm the new password.")
            .Equal(r => r.NewPassword).When(r => !string.IsNullOrEmpty(r.NewPassword) && !string.IsNullOrEmpty(r.ConfirmPassword))
                .WithMessage("The passwords do not match.");
    }
}
