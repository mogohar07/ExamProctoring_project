namespace ExamProctoring.Application.Accounts;

// 201 body for instructor creation (TL-A). The account waits for activation: no password exists and none is ever
// returned. The activation link was emailed to the instructor and expires at ActivationLinkExpiresAt.
public sealed record CreateInstructorResponse(
    Guid Id,
    string FullName,
    string Email,
    string Role,
    string AccountStatus,
    DateTimeOffset ActivationLinkExpiresAt,
    IReadOnlyList<Guid> CourseIds);

// 201 body for POST /api/admin/students (Phase 11, TL-B, K2). No password of any kind is returned: InitialPassword says
// how the student gets their first one ("national_id": the account email tells them to sign in with their National ID;
// "activation_link": a single-use link was emailed). SubjectIds are the courses the student was also enrolled in, and
// SubjectId is the first of them (kept for clients that read one course).
public sealed record CreateStudentResponse(
    Guid Id,
    string FullName,
    string Email,
    string Role,
    string AcademicId,
    string AccountStatus,
    string InitialPassword,
    Guid? SubjectId,
    IReadOnlyList<Guid> SubjectIds)
{
    public override string ToString() => $"CreateStudentResponse {{ Id = {Id}, Role = {Role} }}";
}
