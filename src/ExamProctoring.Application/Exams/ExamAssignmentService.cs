using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Academics;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Exams;

public sealed record ExamAssignmentsRequest(IReadOnlyList<string?>? StudentIds, IReadOnlyList<string?>? GroupIds)
{
    public const int MaxStudents = 2000;
    public const int MaxGroups = 200;

    // SpecificStudents, SpecificGroups or AllActiveStudents. Optional: when missing, the exam keeps its current mode.
    // Phase 12: accepted only for an exam published before Phase 12 that still uses one of these modes.
    public string? AccessMode { get; init; }
}

public sealed record AssignedGroupResponse(Guid Id, string Name, int StudentCount);

public sealed record ExamAssignmentsResponse(
    Guid ExamId,
    // Legacy field, always false since the AddExamAccessMode migration (kept so older clients still parse the response).
    bool AssignSubjectStudents,
    IReadOnlyList<PersonResponse> Students,
    IReadOnlyList<AssignedGroupResponse> Groups,
    // Distinct active students who may take the exam under the access mode.
    int EligibleStudentCount,
    // True when the access mode is AllActiveStudents (pre-Phase 12 exams only).
    bool OpenToAllStudents)
{
    // The access mode: CourseEnrollment, or a pre-Phase 12 mode on an exam published before Phase 12.
    public string? AccessMode { get; init; }
}

// Who may take an exam is decided by its access mode (ExamAccessMode). From Phase 12 (TL-E, U-4, U-7) it is
// CourseEnrollment: every active student with an active enrollment in the exam's course, and nobody picks students.
// Exams published before Phase 12 keep the mode the instructor chose (directly assigned students, members of assigned
// groups, or every active student) until they end, and only those exams accept PUT /api/exams/{id}/assignments.
public sealed class ExamAssignmentService(
    IAppDbContext db, AcademicService academics, IClock clock, ICurrentUser currentUser,
    ILogger<ExamAssignmentService> logger)
{
    public async Task<Result<ExamAssignmentsResponse>> GetAsync(string examId, CancellationToken ct)
    {
        if (!Guid.TryParse(examId, out var id)
            || await db.Exams.ManagedBy(db, currentUser.UserId).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) is not { } exam)
            return Result<ExamAssignmentsResponse>.Failure(ExamNotFound());

        return Result<ExamAssignmentsResponse>.Success(await BuildAsync(exam, ct));
    }

    // PUT /api/exams/{id}/assignments replaces the directly assigned students and groups. Allowed until the exam ends
    // (not for a cancelled exam).
    public async Task<Result<ExamAssignmentsResponse>> ReplaceAsync(string examId, ExamAssignmentsRequest request, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var studentIds = ParseIds(request.StudentIds, ExamAssignmentsRequest.MaxStudents, "studentIds", errors);
        var groupIds = ParseIds(request.GroupIds, ExamAssignmentsRequest.MaxGroups, "groupIds", errors);
        ExamAccessMode? requestedMode = null;
        if (request.AccessMode is not null)
        {
            if (ExamAccessModes.TryParse(request.AccessMode, out var parsedMode))
                requestedMode = parsedMode;
            else
                errors["accessMode"] = [$"Use one of: {string.Join(", ", ExamAccessModes.All)}."];
        }

        if (errors.Count > 0)
            return Result<ExamAssignmentsResponse>.Failure(Invalid(errors));
        if (!Guid.TryParse(examId, out var id))
            return Result<ExamAssignmentsResponse>.Failure(ExamNotFound());

        var me = currentUser.UserId;
        var inScope = academics.StudentsInScopeOf(me);
        var allowedStudents = await db.Users.Where(u => studentIds.Contains(u.Id) && inScope.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        if (allowedStudents.Count != studentIds.Count)
            errors["studentIds"] = ["One or more students are not in your subjects or groups."];
        var allowedGroups = await db.GroupInstructors.Where(g => groupIds.Contains(g.GroupId) && g.InstructorId == me).Select(g => g.GroupId).ToListAsync(ct);
        if (allowedGroups.Count != groupIds.Count)
            errors["groupIds"] = ["One or more groups are not assigned to you."];
        if (errors.Count > 0)
            return Result<ExamAssignmentsResponse>.Failure(Invalid(errors));

        var now = clock.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await db.Exams.ManagedBy(db, me)
            .Where(e => e.Id == id && e.Status != ExamStatus.Cancelled && e.StartsAt.AddMinutes(e.DurationMinutes) > now)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Title, e => e.Title), ct);
        if (locked == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            var exists = await db.Exams.ManagedBy(db, me).AnyAsync(e => e.Id == id, ct);
            return Result<ExamAssignmentsResponse>.Failure(exists
                ? new AppError(ErrorCodes.ExamNotEditable, "Students can no longer be assigned to this exam.")
                : ExamNotFound());
        }

        var exam = await db.Exams.SingleAsync(e => e.Id == id, ct);
        if (exam.Status != ExamStatus.Published || !ExamAccessModes.IsLegacy(exam.AccessMode)
            || (requestedMode is { } chosen && !ExamAccessModes.IsLegacy(chosen)))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<ExamAssignmentsResponse>.Failure(new AppError(ErrorCodes.ExamAudienceByCourse,
                "Exams are given to every student enrolled in their course, so students and groups are not picked. Set the exam's course and enroll the students in it."));
        }

        await db.ExamStudentAssignments.Where(a => a.ExamId == id).ExecuteDeleteAsync(ct);
        await db.ExamGroupAssignments.Where(a => a.ExamId == id).ExecuteDeleteAsync(ct);
        db.ExamStudentAssignments.AddRange(studentIds.Select(s => new ExamStudentAssignment { ExamId = id, StudentId = s, AssignedAt = now }));
        db.ExamGroupAssignments.AddRange(groupIds.Select(g => new ExamGroupAssignment { ExamId = id, GroupId = g, AssignedAt = now }));
        if (requestedMode is { } mode)
            exam.AccessMode = mode;
        exam.AssignSubjectStudents = false;
        await db.SaveChangesAsync(ct);

        // A published exam must keep an audience: refuse a change that leaves nobody able to take it.
        if (exam.Status == ExamStatus.Published && await EligibleCountAsync(exam, ct) == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<ExamAssignmentsResponse>.Failure(new AppError(ErrorCodes.ExamAudienceRequired,
                "A published exam must keep at least one active student who can take it under its access mode."));
        }

        await transaction.CommitAsync(ct);
        logger.LogInformation("Instructor {InstructorId} set the audience of exam {ExamId} ({Mode}; {Students} students, {Groups} groups).",
            me, id, exam.AccessMode?.ToString() ?? "none", studentIds.Count, groupIds.Count);

        return Result<ExamAssignmentsResponse>.Success(await BuildAsync(exam, ct));
    }

    // The exams a student may take, by each exam's access mode. Used by the student exam list, the exam details and every
    // attempt operation (start, resume, answer, submit, results), so a student outside the audience sees none of them.
    // CourseEnrollment (Q14): an active enrollment in the exam's course gives the exam, including to a student enrolled
    // after it was published; a student whose enrollment ends keeps only an exam they already started an attempt on, so
    // they can finish it and later see their result.
    public IQueryable<Exam> ExamsAssignedTo(Guid studentId)
    {
        var activeStudent = ActiveStudents().Where(id => id == studentId);
        return db.Exams.Where(e =>
            (e.AccessMode == ExamAccessMode.CourseEnrollment
                && ((activeStudent.Any() && db.SubjectStudents.Any(m => m.SubjectId == e.SubjectId && m.StudentId == studentId && m.Status == EnrollmentStatus.Active))
                    || db.ExamAttempts.Any(a => a.ExamId == e.Id && a.StudentId == studentId)))
            || (e.AccessMode == ExamAccessMode.SpecificStudents
                && db.ExamStudentAssignments.Any(a => a.ExamId == e.Id && a.StudentId == studentId))
            || (e.AccessMode == ExamAccessMode.SpecificGroups
                && db.ExamGroupAssignments.Any(a => a.ExamId == e.Id && db.GroupStudents.Any(g => g.GroupId == a.GroupId && g.StudentId == studentId)))
            || (e.AccessMode == ExamAccessMode.AllActiveStudents && activeStudent.Any()));
    }

    // Active students who may take the exam (reports, publish check).
    public async Task<int> EligibleCountAsync(Exam exam, CancellationToken ct) => await (await EligibleActiveStudentIdsAsync(exam, ct)).CountAsync(ct);

    // The ids of the active students who may take the exam (reports, notifications).
    public Task<IQueryable<Guid>> EligibleActiveStudentIdsAsync(Exam exam, CancellationToken ct) =>
        Task.FromResult(EligibleStudents(exam));

    // Active accounts with the Student role.
    private IQueryable<Guid> ActiveStudents()
    {
        var studentRole = db.Roles.Where(r => r.Name == RoleNames.Student).Select(r => r.Id);
        return db.Users.Where(u => u.AccountStatus == AccountStatus.Active
                && db.UserRoles.Any(ur => ur.UserId == u.Id && studentRole.Contains(ur.RoleId)))
            .Select(u => u.Id);
    }

    // Active students in the exam's audience under its access mode (none while no mode is chosen, or for a
    // CourseEnrollment exam with no course).
    private IQueryable<Guid> EligibleStudents(Exam exam)
    {
        var active = ActiveStudents();
        return exam.AccessMode switch
        {
            ExamAccessMode.SpecificStudents => active.Where(id => db.ExamStudentAssignments.Any(a => a.ExamId == exam.Id && a.StudentId == id)),
            ExamAccessMode.SpecificGroups => active.Where(id => db.GroupStudents.Any(g => g.StudentId == id
                && db.ExamGroupAssignments.Any(a => a.ExamId == exam.Id && a.GroupId == g.GroupId))),
            ExamAccessMode.AllActiveStudents => active,
            ExamAccessMode.CourseEnrollment when exam.SubjectId is { } subjectId => active.Where(id =>
                db.SubjectStudents.Any(m => m.SubjectId == subjectId && m.StudentId == id && m.Status == EnrollmentStatus.Active)),
            _ => active.Where(_ => false),
        };
    }

    private async Task<ExamAssignmentsResponse> BuildAsync(Exam exam, CancellationToken ct)
    {
        var students = await db.Users.AsNoTracking()
            .Where(u => db.ExamStudentAssignments.Any(a => a.ExamId == exam.Id && a.StudentId == u.Id))
            .OrderBy(u => u.FullName).ThenBy(u => u.Id)
            .Select(u => new PersonResponse(u.Id, u.FullName, u.Email!)).ToListAsync(ct);
        var groups = await db.Groups.AsNoTracking()
            .Where(g => db.ExamGroupAssignments.Any(a => a.ExamId == exam.Id && a.GroupId == g.Id))
            .OrderBy(g => g.Name).ThenBy(g => g.Id)
            .Select(g => new AssignedGroupResponse(g.Id, g.Name, db.GroupStudents.Count(m => m.GroupId == g.Id))).ToListAsync(ct);
        var count = await EligibleStudents(exam).CountAsync(ct);
        return new ExamAssignmentsResponse(exam.Id, false, students, groups, count, exam.AccessMode == ExamAccessMode.AllActiveStudents)
        {
            AccessMode = exam.AccessMode?.ToString(),
        };
    }

    private static List<Guid> ParseIds(IReadOnlyList<string?>? values, int max, string field, Dictionary<string, string[]> errors)
    {
        values ??= [];
        if (values.Count > max)
        {
            errors[field] = [$"At most {max} entries are allowed."];
            return [];
        }

        var ids = new List<Guid>();
        foreach (var value in values)
        {
            if (!Guid.TryParse(value, out var parsed))
            {
                errors[field] = ["Every entry must be a valid id."];
                return [];
            }

            if (!ids.Contains(parsed))
                ids.Add(parsed);
        }

        return ids;
    }

    private static AppError Invalid(Dictionary<string, string[]> errors) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);

    private static AppError ExamNotFound() => new(ErrorCodes.ExamNotFound, "The exam was not found.");
}
