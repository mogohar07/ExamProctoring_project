using ExamProctoring.Domain.Exams;
using FluentValidation;

namespace ExamProctoring.Application.Exams;

public sealed class ExamSettingsRequestValidator : AbstractValidator<ExamSettingsRequest>
{
    public ExamSettingsRequestValidator()
    {
        RuleFor(r => r.SubjectId)
            .Must(id => string.IsNullOrWhiteSpace(id) || Guid.TryParse(id, out _)).WithMessage("Subject id is not valid.");
        RuleFor(r => r.PlannedTotalMarks)
            .Must(total => total is null || QuestionRules.MarksAreValid(total.Value))
                .WithMessage($"Planned total marks must be greater than 0, at most {QuestionRules.MaxMarks}, with at most 2 decimals.");
        RuleFor(r => r.Instructions)
            .Must(text => text is null || text.Trim().Length <= ExamSettingsRequest.InstructionsMaxLength)
                .WithMessage($"Instructions must be at most {ExamSettingsRequest.InstructionsMaxLength} characters.");
        RuleFor(r => r.PassMarkPercent)
            .Must(pass => pass is null or > 0 and <= 100 && (pass is null || decimal.Round(pass.Value, 2) == pass.Value))
                .WithMessage("Pass mark must be a percentage greater than 0 and at most 100, with at most 2 decimals.");
        RuleFor(r => r.CreationMethod)
            .Must(method => method is null || ExamSettingsRequest.CreationMethods.Contains(method))
                .WithMessage("Creation method must be manual or word.");
    }
}
