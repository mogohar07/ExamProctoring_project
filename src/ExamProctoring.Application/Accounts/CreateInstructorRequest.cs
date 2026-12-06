namespace ExamProctoring.Application.Accounts;

// POST /api/admin/instructors (§6.4, TL-A): full name, email and, optionally, the courses (subject ids) the instructor
// teaches. There is no role field, so an extra JSON property such as "role" is never bound and the account is always an
// Instructor. Nullable so that a missing field is reported as validation_failed.
public sealed record CreateInstructorRequest(string? FullName, string? Email, IReadOnlyList<string?>? CourseIds = null)
{
    public const int MaxCourses = 50;
}
