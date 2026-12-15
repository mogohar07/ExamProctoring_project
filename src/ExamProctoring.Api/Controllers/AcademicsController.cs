using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Application.Academics;
using ExamProctoring.Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamProctoring.Api.Controllers;

// Subjects and groups, managed by Admins.
[ApiController]
[Route("api/admin")]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
public sealed class AdminAcademicsController(AcademicService academics) : ControllerBase
{
    // Optional status filter: ?status=Active or ?status=Archived (all subjects when left out).
    [HttpGet("subjects")]
    public async Task<IActionResult> ListSubjects([FromQuery] SubjectListQuery query, CancellationToken ct) =>
        Respond(await academics.ListSubjectsAsync(query, ct));

    [HttpGet("subjects/{id}")]
    public async Task<IActionResult> GetSubject(string id, CancellationToken ct) => Respond(await academics.GetSubjectAsync(id, ct));

    [HttpPost("subjects")]
    public async Task<IActionResult> CreateSubject(SubjectRequest request, CancellationToken ct) =>
        Respond(await academics.CreateSubjectAsync(request, ct), StatusCodes.Status201Created);

    [HttpPut("subjects/{id}")]
    public async Task<IActionResult> UpdateSubject(string id, SubjectRequest request, CancellationToken ct) =>
        Respond(await academics.UpdateSubjectAsync(id, request, ct));

    // 409 subject_in_use while exams belong to the subject.
    [HttpDelete("subjects/{id}")]
    public async Task<IActionResult> DeleteSubject(string id, CancellationToken ct) => NoContentOr(await academics.DeleteSubjectAsync(id, ct));

    // An archived subject keeps its members, exams and results but takes no new members, exams or imports.
    // 409 subject_status_unchanged when it is already archived (or already active, for restore).
    [HttpPost("subjects/{id}/archive")]
    public async Task<IActionResult> ArchiveSubject(string id, CancellationToken ct) => Respond(await academics.ArchiveSubjectAsync(id, ct));

    [HttpPost("subjects/{id}/restore")]
    public async Task<IActionResult> RestoreSubject(string id, CancellationToken ct) => Respond(await academics.RestoreSubjectAsync(id, ct));

    // 409 subject_archived for an archived subject.
    [HttpPost("subjects/{id}/instructors")]
    public async Task<IActionResult> AddSubjectInstructors(string id, MembersRequest request, CancellationToken ct) =>
        Respond(await academics.AddSubjectInstructorsAsync(id, request, ct));

    [HttpDelete("subjects/{id}/instructors/{userId}")]
    public async Task<IActionResult> RemoveSubjectInstructor(string id, string userId, CancellationToken ct) =>
        NoContentOr(await academics.RemoveSubjectMemberAsync(id, userId, instructor: true, ct));

    // Phase 10, Q17: makes the instructor the course's responsible instructor; the former one leaves the course. 409
    // responsible_instructor_unchanged when they already are. Allowed on an archived course.
    [HttpPut("subjects/{id}/responsible-instructor")]
    public async Task<IActionResult> SetResponsibleInstructor(string id, ResponsibleInstructorRequest request, CancellationToken ct) =>
        Respond(await academics.SetResponsibleInstructorAsync(id, request, ct));

    [HttpPost("subjects/{id}/students")]
    public async Task<IActionResult> AddSubjectStudents(string id, MembersRequest request, CancellationToken ct) =>
        Respond(await academics.AddSubjectStudentsAsync(id, request, ct));

    [HttpDelete("subjects/{id}/students/{userId}")]
    public async Task<IActionResult> RemoveSubjectStudent(string id, string userId, CancellationToken ct) =>
        NoContentOr(await academics.RemoveSubjectMemberAsync(id, userId, instructor: false, ct));

    [HttpGet("groups")]
    public async Task<IActionResult> ListGroups([FromQuery] AcademicListQuery query, CancellationToken ct) =>
        Respond(await academics.ListGroupsAsync(query, ct));

    [HttpGet("groups/{id}")]
    public async Task<IActionResult> GetGroup(string id, CancellationToken ct) => Respond(await academics.GetGroupAsync(id, ct));

    [HttpPost("groups")]
    public async Task<IActionResult> CreateGroup(GroupRequest request, CancellationToken ct) =>
        Respond(await academics.CreateGroupAsync(request, ct), StatusCodes.Status201Created);

    [HttpPut("groups/{id}")]
    public async Task<IActionResult> UpdateGroup(string id, GroupRequest request, CancellationToken ct) =>
        Respond(await academics.UpdateGroupAsync(id, request, ct));

    [HttpDelete("groups/{id}")]
    public async Task<IActionResult> DeleteGroup(string id, CancellationToken ct) => NoContentOr(await academics.DeleteGroupAsync(id, ct));

    [HttpPost("groups/{id}/instructors")]
    public async Task<IActionResult> AddGroupInstructors(string id, MembersRequest request, CancellationToken ct) =>
        Respond(await academics.AddGroupInstructorsAsync(id, request, ct));

    [HttpDelete("groups/{id}/instructors/{userId}")]
    public async Task<IActionResult> RemoveGroupInstructor(string id, string userId, CancellationToken ct) =>
        NoContentOr(await academics.RemoveGroupMemberAsync(id, userId, instructor: true, ct));

    [HttpPost("groups/{id}/students")]
    public async Task<IActionResult> AddGroupStudents(string id, MembersRequest request, CancellationToken ct) =>
        Respond(await academics.AddGroupStudentsAsync(id, request, ct));

    [HttpDelete("groups/{id}/students/{userId}")]
    public async Task<IActionResult> RemoveGroupStudent(string id, string userId, CancellationToken ct) =>
        NoContentOr(await academics.RemoveGroupMemberAsync(id, userId, instructor: false, ct));

    private IActionResult Respond<T>(Result<T> result, int status = StatusCodes.Status200OK) =>
        result.IsSuccess ? StatusCode(status, result.Value) : this.ToProblem(result.Error!);

    private IActionResult NoContentOr(Result<bool> result) => result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
}

// Reads for signed-in users: the caller's subjects (any role).
[ApiController]
[Route("api")]
public sealed class SubjectsController(AcademicService academics) : ControllerBase
{
    // Admin: every subject; Instructor: the subjects they teach; Student: the subjects they are enrolled in.
    [HttpGet("subjects")]
    public async Task<IActionResult> ListMySubjects(CancellationToken ct) => Ok(new { items = await academics.ListMySubjectsAsync(ct) });
}

// The groups and students an instructor works with.
[ApiController]
[Route("api")]
[Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
public sealed class InstructorAcademicsController(AcademicService academics) : ControllerBase
{
    [HttpGet("groups")]
    public async Task<IActionResult> ListMyGroups([FromQuery] AcademicListQuery query, CancellationToken ct) =>
        Respond(await academics.ListGroupsAsync(query, ct, onlyMine: true));

    [HttpGet("groups/{id}")]
    public async Task<IActionResult> GetGroup(string id, CancellationToken ct) => Respond(await academics.GetGroupAsync(id, ct));

    // Students are enrolled only by the Admin (course creation with its Excel sheet, or the Admin's course and group
    // pages). Instructors see their courses' students but cannot add or remove any: 403 students_managed_by_admin.
    [HttpPost("groups/{id}/students")]
    public IActionResult AddGroupStudents(string id) => this.ToProblem(StudentsManagedByAdmin());

    [HttpDelete("groups/{id}/students/{userId}")]
    public IActionResult RemoveGroupStudent(string id, string userId) => this.ToProblem(StudentsManagedByAdmin());

    private static AppError StudentsManagedByAdmin() => new(ErrorCodes.StudentsManagedByAdmin,
        "Students are enrolled by the Admin. Instructors can view the students of their courses but cannot add or remove them.");

    // Phase 10 (C5): the students enrolled in one of the instructor's courses; another course is 404.
    [HttpGet("subjects/{id}/students")]
    public async Task<IActionResult> ListCourseStudents(string id, [FromQuery] AcademicListQuery query, CancellationToken ct) =>
        Respond(await academics.ListCourseStudentsAsync(id, query, ct));

    // Students the instructor may assign exams to.
    [HttpGet("instructor/students")]
    public async Task<IActionResult> ListStudents([FromQuery] AcademicListQuery query, CancellationToken ct) =>
        Respond(await academics.ListStudentsInScopeAsync(query, ct));

    private IActionResult Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
}
