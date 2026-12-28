using ExamProctoring.Application.Accounts.Students;
using ExamProctoring.Application.Auth;
using ExamProctoring.Application.Common;
using FluentValidation;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Accounts;

// An uploaded file as the API received it. The content is read into memory by the controller (at most 5 MB each).
public sealed record UploadedFile(string? FileName, byte[] Content)
{
    public override string ToString() => $"UploadedFile {{ Length = {Content.Length} }}";
}

// POST /api/admin/students (multipart/form-data, Phase 11, U-6). The Admin enters the student's name, Academic ID and
// National ID number; the email is generated as {AcademicId}@{UniversityDomain} and the first password follows
// StudentAccounts:InitialPassword, exactly as for a per-course import. The National ID photo and the college ID pair
// (number with photo) are optional. SubjectIds, when given, also enroll the student in those active courses: the form sends
// the subjectId field once for each course.
public sealed record CreateStudentRequest(
    string? FullName,
    string? AcademicId,
    string? NationalIdNumber,
    UploadedFile? NationalIdImage,
    string? CollegeStudentId,
    UploadedFile? CollegeIdImage,
    IReadOnlyList<string?>? SubjectIds = null)
{
    public const int IdNumberMaxLength = 30;

    public const int MaxCourses = CreateInstructorRequest.MaxCourses;

    public override string ToString() => "CreateStudentRequest { }";
}

public sealed class CreateStudentRequestValidator : AbstractValidator<CreateStudentRequest>
{
    public CreateStudentRequestValidator(IOptions<StudentAccountOptions> options)
    {
        var settings = options.Value;
        RuleFor(r => r.FullName).ValidFullName();

        RuleFor(r => r.AcademicId)
            .Must(id => !string.IsNullOrWhiteSpace(id)).WithMessage("The Academic ID is required.")
            .Must(id => AcademicIdentityRules.AcademicIdError(AcademicIdentityRules.Normalize(id), settings) is null)
                .When(r => !string.IsNullOrWhiteSpace(r.AcademicId), ApplyConditionTo.CurrentValidator)
                .WithMessage(r => AcademicIdentityRules.AcademicIdError(AcademicIdentityRules.Normalize(r.AcademicId), settings)!);

        RuleFor(r => r.NationalIdNumber)
            .Must(id => !string.IsNullOrWhiteSpace(id)).WithMessage("The National ID number is required.")
            .Must(id => AcademicIdentityRules.NationalIdError(AcademicIdentityRules.Normalize(id), settings.NationalIdFormat) is null)
                .When(r => !string.IsNullOrWhiteSpace(r.NationalIdNumber), ApplyConditionTo.CurrentValidator)
                .WithMessage(r => AcademicIdentityRules.NationalIdError(AcademicIdentityRules.Normalize(r.NationalIdNumber), settings.NationalIdFormat)!);

        // The National ID photo is optional; when sent it must be a valid image.
        Image(r => r.NationalIdImage, nameof(CreateStudentRequest.NationalIdImage));

        // The college ID is optional. A number needs its photo; a photo alone is recorded under the Academic ID.
        RuleFor(r => r.CollegeStudentId)
            .Must(n => n is null || n.Trim().Length <= CreateStudentRequest.IdNumberMaxLength)
                .WithMessage($"The number must be at most {CreateStudentRequest.IdNumberMaxLength} characters.")
            .Must(n => n is null || !n.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                .WithMessage("The number contains invalid characters.");
        // The college ID photo may come alone: the card then gets the student's Academic ID as its number.
        RuleFor(r => r.CollegeIdImage)
            .Must(i => i is not null).When(r => !string.IsNullOrWhiteSpace(r.CollegeStudentId))
            .WithMessage("The college ID photo is required with its number.");
        Image(r => r.CollegeIdImage, nameof(CreateStudentRequest.CollegeIdImage));

        // Reported under the name of the form field.
        RuleFor(r => r.SubjectIds)
            .Must(ids => ids is null || ids.Count <= CreateStudentRequest.MaxCourses)
                .WithMessage($"At most {CreateStudentRequest.MaxCourses} courses can be chosen at once.")
            .Must(ids => ids is null || ids.All(id => Guid.TryParse(id, out _)))
                .WithMessage("Every course id must be a valid id.")
            .OverridePropertyName("SubjectId");
    }

    private void Image(Func<CreateStudentRequest, UploadedFile?> image, string field)
    {
        RuleFor(r => image(r))
            .Must(i => i!.Content.Length > 0).WithMessage("The photo is empty.").OverridePropertyName(field)
            .Must(i => i!.Content.Length <= IdentityImageInspector.MaxBytes).WithMessage("The photo must be at most 5 MB.")
            .Must(i => i!.Content.Length == 0 || i.Content.Length > IdentityImageInspector.MaxBytes || IdentityImageInspector.Detect(i.Content) is not null)
                .WithMessage("The photo must be a valid JPG, PNG or WebP image.")
            .When(r => image(r) is not null);
    }
}
