using FluentValidation;

namespace ExamProctoring.Application.Auth;

// POST /api/auth/activate (TL-A). The token comes from the emailed activation link.
public sealed record ActivateAccountRequest(string? Token, string? NewPassword, string? ConfirmPassword)
{
    public override string ToString() => "ActivateAccountRequest { }";
}

// The password policy itself is checked by AccountActivationService with Identity's configured validators.
public sealed class ActivateAccountRequestValidator : AbstractValidator<ActivateAccountRequest>
{
    // A token is 43 Base64Url characters; anything far longer is not a token.
    private const int MaxTokenLength = 200;

    public ActivateAccountRequestValidator()
    {
        RuleFor(r => r.Token)
            .Must(token => !string.IsNullOrWhiteSpace(token)).WithMessage("The activation token is required.")
            .Must(token => token is null || token.Length <= MaxTokenLength).WithMessage("The activation token is invalid.");

        RuleFor(r => r.NewPassword)
            .NotEmpty().WithMessage("New password is required.");

        RuleFor(r => r.ConfirmPassword)
            .NotEmpty().WithMessage("Please confirm the new password.")
            .Equal(r => r.NewPassword).When(r => !string.IsNullOrEmpty(r.NewPassword) && !string.IsNullOrEmpty(r.ConfirmPassword))
                .WithMessage("The passwords do not match.");
    }
}
