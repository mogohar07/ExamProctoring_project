using ExamProctoring.Application.Auth;
using FluentValidation;

namespace ExamProctoring.Application.Accounts;

// The same full-name and email rules as student sign-up (§2.2). Course ids, when given, must be ids; whether each course
// exists and is not archived is checked by the service.
public sealed class CreateInstructorRequestValidator : AbstractValidator<CreateInstructorRequest>
{
    public CreateInstructorRequestValidator()
    {
        RuleFor(r => r.FullName).ValidFullName();

        RuleFor(r => r.Email).ValidEmail();

        RuleFor(r => r.CourseIds)
            .Must(ids => ids is null || ids.Count <= CreateInstructorRequest.MaxCourses)
                .WithMessage($"At most {CreateInstructorRequest.MaxCourses} courses can be assigned at once.")
            .Must(ids => ids is null || ids.All(id => Guid.TryParse(id, out _)))
                .WithMessage("Every course id must be a valid id.");
    }
}
