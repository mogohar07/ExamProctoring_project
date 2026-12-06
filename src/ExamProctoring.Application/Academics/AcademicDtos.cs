using ExamProctoring.Domain.Academics;
using FluentValidation;

namespace ExamProctoring.Application.Academics;

// AcademicYear and Semester are optional. On an update, a field left out (null) keeps its current value and an empty
// string clears it, so a client that does not know these fields yet never erases them.
public sealed record SubjectRequest(string? Name, string? Code, string? Description, string? AcademicYear = null, string? Semester = null);

public sealed record GroupRequest(string? Name, string? SubjectId);

// Adds several members at once. Ids that are already members are skipped, so a member is never added twice.
public sealed record MembersRequest(IReadOnlyList<string?>? UserIds);

public sealed record MembersResult(int Added, int AlreadyAssigned);

// PUT /api/admin/subjects/{id}/responsible-instructor (Phase 10, Q17).
// KeepFormerAsCoInstructor (Phase 10): true keeps the former responsible instructor in the course as a co-instructor
// (they keep access and the exams they own); false or left out removes them, and their exams in the course move to the
// new responsible instructor.
public sealed record ResponsibleInstructorRequest(string? InstructorId, bool? KeepFormerAsCoInstructor = null);

public sealed record PersonResponse(Guid Id, string FullName, string Email);

// Status is "Active" or "Archived".
public sealed record SubjectSummaryResponse(
    Guid Id, string Name, string? Code, string? Description, int InstructorCount, int StudentCount, DateTimeOffset CreatedAt,
    string? AcademicYear, string? Semester, string Status, DateTimeOffset UpdatedAt, DateTimeOffset? ArchivedAt,
    Guid? ResponsibleInstructorId = null);

public sealed record SubjectDetailResponse(
    Guid Id, string Name, string? Code, string? Description, DateTimeOffset CreatedAt,
    IReadOnlyList<PersonResponse> Instructors, IReadOnlyList<PersonResponse> Students,
    string? AcademicYear, string? Semester, string Status, DateTimeOffset UpdatedAt, DateTimeOffset? ArchivedAt,
    PersonResponse? ResponsibleInstructor = null);

public sealed record GroupSummaryResponse(
    Guid Id, string Name, Guid? SubjectId, string? SubjectName, int InstructorCount, int StudentCount, DateTimeOffset CreatedAt);

public sealed record GroupDetailResponse(
    Guid Id, string Name, Guid? SubjectId, string? SubjectName, DateTimeOffset CreatedAt,
    IReadOnlyList<PersonResponse> Instructors, IReadOnlyList<PersonResponse> Students);

// The short form every role can read: what the exam form's subject picker needs. An Archived subject cannot be chosen
// for an exam.
// IsResponsible is set only for an instructor: true for the course they are responsible for, false where they are a
// co-instructor (Q8). Null for Admins and Students.
public sealed record SubjectOptionResponse(Guid Id, string Name, string? Code, string Status, bool? IsResponsible = null);

public sealed record PageResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record AcademicListQuery(string? Search, int? Page, int? PageSize)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
}

// The Admin subject list: AcademicListQuery plus an optional status filter ("Active" or "Archived"; all when left out).
public sealed record SubjectListQuery(string? Search, int? Page, int? PageSize, string? Status)
{
    public AcademicListQuery Paging => new(Search, Page, PageSize);
}

public sealed class SubjectListQueryValidator : AbstractValidator<SubjectListQuery>
{
    public SubjectListQueryValidator()
    {
        RuleFor(q => q.Search).Must(s => s is null || s.Trim().Length <= 200).WithMessage("Search must be at most 200 characters.");
        RuleFor(q => q.Page).Must(p => p is null or >= 1).WithMessage("Page must be 1 or greater.");
        RuleFor(q => q.PageSize).Must(p => p is null or >= 1 and <= AcademicListQuery.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {AcademicListQuery.MaxPageSize}.");
        RuleFor(q => q.Status)
            .Must(s => s is null || Enum.GetNames<SubjectStatus>().Contains(s.Trim(), StringComparer.OrdinalIgnoreCase))
            .WithMessage("Status must be Active or Archived.");
    }
}

public sealed class AcademicListQueryValidator : AbstractValidator<AcademicListQuery>
{
    public AcademicListQueryValidator()
    {
        RuleFor(q => q.Search).Must(s => s is null || s.Trim().Length <= 200).WithMessage("Search must be at most 200 characters.");
        RuleFor(q => q.Page).Must(p => p is null or >= 1).WithMessage("Page must be 1 or greater.");
        RuleFor(q => q.PageSize).Must(p => p is null or >= 1 and <= AcademicListQuery.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {AcademicListQuery.MaxPageSize}.");
    }
}

public sealed class SubjectRequestValidator : AbstractValidator<SubjectRequest>
{
    public SubjectRequestValidator()
    {
        RuleFor(r => r.Name)
            .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name is required.")
            .Must(n => n is null || n.Trim().Length <= Subject.NameMaxLength).WithMessage($"Name must be at most {Subject.NameMaxLength} characters.")
            .Must(n => n is null || !n.Any(char.IsControl)).WithMessage("Name must not contain control characters.");
        RuleFor(r => r.Code)
            .Must(c => c is null || c.Trim().Length <= Subject.CodeMaxLength).WithMessage($"Code must be at most {Subject.CodeMaxLength} characters.")
            .Must(c => c is null || !c.Any(char.IsControl)).WithMessage("Code must not contain control characters.");
        RuleFor(r => r.Description)
            .Must(d => d is null || d.Trim().Length <= Subject.DescriptionMaxLength).WithMessage($"Description must be at most {Subject.DescriptionMaxLength} characters.");
        RuleFor(r => r.AcademicYear)
            .Must(y => y is null || y.Trim().Length <= Subject.AcademicYearMaxLength).WithMessage($"Academic year must be at most {Subject.AcademicYearMaxLength} characters.")
            .Must(y => y is null || !y.Any(char.IsControl)).WithMessage("Academic year must not contain control characters.");
        RuleFor(r => r.Semester)
            .Must(m => m is null || m.Trim().Length <= Subject.SemesterMaxLength).WithMessage($"Semester must be at most {Subject.SemesterMaxLength} characters.")
            .Must(m => m is null || !m.Any(char.IsControl)).WithMessage("Semester must not contain control characters.");
    }
}

public sealed class GroupRequestValidator : AbstractValidator<GroupRequest>
{
    public GroupRequestValidator()
    {
        RuleFor(r => r.Name)
            .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name is required.")
            .Must(n => n is null || n.Trim().Length <= StudyGroup.NameMaxLength).WithMessage($"Name must be at most {StudyGroup.NameMaxLength} characters.")
            .Must(n => n is null || !n.Any(char.IsControl)).WithMessage("Name must not contain control characters.");
        RuleFor(r => r.SubjectId)
            .Must(id => string.IsNullOrWhiteSpace(id) || Guid.TryParse(id, out _)).WithMessage("Subject id is not valid.");
    }
}

public sealed class MembersRequestValidator : AbstractValidator<MembersRequest>
{
    public const int MaxIds = 500;

    public MembersRequestValidator()
    {
        RuleFor(r => r.UserIds)
            .Must(ids => ids is { Count: > 0 }).WithMessage("At least one user id is required.")
            .Must(ids => ids is null || ids.Count <= MaxIds).WithMessage($"At most {MaxIds} users can be added at once.")
            .Must(ids => ids is null || ids.All(id => Guid.TryParse(id, out _))).WithMessage("Every user id must be a valid id.");
    }
}
