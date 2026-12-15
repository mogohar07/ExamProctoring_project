using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Academics;

// Subjects, groups and their members. Admins manage everything; an instructor reads the subjects and groups they are
// assigned to and manages the students of their own groups; a student reads the subjects they are enrolled in. Every
// change to a subject, a group or their members is written to the audit log in the same save as the change.
public sealed class AcademicService(
    IAppDbContext db,
    IValidator<SubjectRequest> subjectValidator,
    IValidator<GroupRequest> groupValidator,
    IValidator<MembersRequest> membersValidator,
    IValidator<AcademicListQuery> listValidator,
    IValidator<SubjectListQuery> subjectListValidator,
    AuditTrail audit,
    Notifications.CourseExamNotifier courseExams,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<AcademicService> logger)
{
    // ---- Subjects (Admin) ----

    public async Task<Result<PageResponse<SubjectSummaryResponse>>> ListSubjectsAsync(SubjectListQuery query, CancellationToken ct)
    {
        if (await Invalid(subjectListValidator, query, ct) is { } invalid)
            return Result<PageResponse<SubjectSummaryResponse>>.Failure(invalid);

        var subjects = db.Subjects.AsNoTracking();
        if (query.Status is not null)
        {
            var status = Enum.Parse<SubjectStatus>(query.Status.Trim(), ignoreCase: true);
            subjects = subjects.Where(s => s.Status == status);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            subjects = subjects.Where(s => s.Name.Contains(search) || (s.Code != null && s.Code.Contains(search)));
        }

        var (page, size) = Paging(query.Paging);
        var total = await subjects.CountAsync(ct);
        var rows = await subjects.OrderBy(s => s.Name).ThenBy(s => s.Id).Skip((page - 1) * size).Take(size)
            .Select(s => new
            {
                Subject = s,
                Instructors = db.SubjectInstructors.Count(i => i.SubjectId == s.Id),
                Students = db.SubjectStudents.Count(x => x.SubjectId == s.Id),
            })
            .ToListAsync(ct);
        var items = rows.Select(r => new SubjectSummaryResponse(r.Subject.Id, r.Subject.Name, r.Subject.Code, r.Subject.Description,
            r.Instructors, r.Students, r.Subject.CreatedAt, r.Subject.AcademicYear, r.Subject.Semester, r.Subject.Status.ToString(),
            r.Subject.UpdatedAt, r.Subject.ArchivedAt, r.Subject.ResponsibleInstructorId)).ToList();
        return Result<PageResponse<SubjectSummaryResponse>>.Success(new(items, page, size, total));
    }

    public async Task<Result<SubjectDetailResponse>> GetSubjectAsync(string subjectId, CancellationToken ct)
    {
        if (!Guid.TryParse(subjectId, out var id) || await db.Subjects.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct) is not { } subject)
            return Result<SubjectDetailResponse>.Failure(SubjectNotFound());

        var instructors = await People(db.SubjectInstructors.Where(x => x.SubjectId == id).Select(x => x.InstructorId), ct);
        var students = await People(db.SubjectStudents.Where(x => x.SubjectId == id).Select(x => x.StudentId), ct);
        var responsible = instructors.SingleOrDefault(p => p.Id == subject.ResponsibleInstructorId);
        return Result<SubjectDetailResponse>.Success(new(subject.Id, subject.Name, subject.Code, subject.Description, subject.CreatedAt,
            instructors, students, subject.AcademicYear, subject.Semester, subject.Status.ToString(), subject.UpdatedAt, subject.ArchivedAt,
            responsible));
    }

    public async Task<Result<SubjectDetailResponse>> CreateSubjectAsync(SubjectRequest request, CancellationToken ct)
    {
        if (await Invalid(subjectValidator, request, ct) is { } invalid)
            return Result<SubjectDetailResponse>.Failure(invalid);

        var now = clock.UtcNow;
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            Name = request.Name!.Trim(),
            Code = Blank(request.Code),
            Description = Blank(request.Description),
            AcademicYear = Blank(request.AcademicYear),
            Semester = Blank(request.Semester),
            Status = SubjectStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (await DuplicateSubjectAsync(subject.Name, subject.Code, null, ct))
            return Result<SubjectDetailResponse>.Failure(DuplicateSubject());

        db.Subjects.Add(subject);
        audit.Stage(AuditActions.CreateSubject, "subject", subject.Id.ToString(), null);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent create with the same name or code won the unique index.
            if (await DuplicateSubjectAsync(subject.Name, subject.Code, subject.Id, CancellationToken.None))
                return Result<SubjectDetailResponse>.Failure(DuplicateSubject());
            throw;
        }

        logger.LogInformation("Admin {AdminId} created subject {SubjectId}.", currentUser.UserId, subject.Id);
        return await GetSubjectAsync(subject.Id.ToString(), ct);
    }

    // A new, checked and unique subject that is not saved yet: the course-with-students creation saves it in the same
    // transaction as the student import, so a refused file never leaves an empty course behind.
    public async Task<Result<Subject>> PrepareNewSubjectAsync(SubjectRequest request, CancellationToken ct)
    {
        if (await Invalid(subjectValidator, request, ct) is { } invalid)
            return Result<Subject>.Failure(invalid);

        var now = clock.UtcNow;
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            Name = request.Name!.Trim(),
            Code = Blank(request.Code),
            Description = Blank(request.Description),
            AcademicYear = Blank(request.AcademicYear),
            Semester = Blank(request.Semester),
            Status = SubjectStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        return await DuplicateSubjectAsync(subject.Name, subject.Code, null, ct)
            ? Result<Subject>.Failure(DuplicateSubject())
            : Result<Subject>.Success(subject);
    }

    // Whether a unique index refused the subject because another one with its name or code was saved meanwhile.
    public Task<bool> SubjectNameOrCodeTakenAsync(Subject subject) =>
        DuplicateSubjectAsync(subject.Name, subject.Code, subject.Id, CancellationToken.None);

    public static AppError DuplicateSubjectError() => DuplicateSubject();

    public async Task<Result<SubjectDetailResponse>> UpdateSubjectAsync(string subjectId, SubjectRequest request, CancellationToken ct)
    {
        if (await Invalid(subjectValidator, request, ct) is { } invalid)
            return Result<SubjectDetailResponse>.Failure(invalid);
        if (!Guid.TryParse(subjectId, out var id) || await db.Subjects.SingleOrDefaultAsync(s => s.Id == id, ct) is not { } subject)
            return Result<SubjectDetailResponse>.Failure(SubjectNotFound());

        subject.Name = request.Name!.Trim();
        subject.Code = Blank(request.Code);
        subject.Description = Blank(request.Description);
        // Left out (null): unchanged. Empty: cleared.
        if (request.AcademicYear is not null)
            subject.AcademicYear = Blank(request.AcademicYear);
        if (request.Semester is not null)
            subject.Semester = Blank(request.Semester);
        if (await DuplicateSubjectAsync(subject.Name, subject.Code, subject.Id, ct))
            return Result<SubjectDetailResponse>.Failure(DuplicateSubject());

        subject.UpdatedAt = clock.UtcNow;
        audit.Stage(AuditActions.UpdateSubject, "subject", subject.Id.ToString(), null);
        await db.SaveChangesAsync(ct);
        return await GetSubjectAsync(subjectId, ct);
    }

    // POST /api/admin/subjects/{id}/archive. The subject keeps its members, exams, results and groups; it takes no new
    // members, exams or imports until it is restored. Exams already in it are not changed. 409 subject_status_unchanged
    // when it is already archived.
    public Task<Result<SubjectDetailResponse>> ArchiveSubjectAsync(string subjectId, CancellationToken ct) =>
        ChangeSubjectStatusAsync(subjectId, SubjectStatus.Archived, ct);

    // POST /api/admin/subjects/{id}/restore. Makes an archived subject Active again.
    public Task<Result<SubjectDetailResponse>> RestoreSubjectAsync(string subjectId, CancellationToken ct) =>
        ChangeSubjectStatusAsync(subjectId, SubjectStatus.Active, ct);

    private async Task<Result<SubjectDetailResponse>> ChangeSubjectStatusAsync(string subjectId, SubjectStatus status, CancellationToken ct)
    {
        if (!Guid.TryParse(subjectId, out var id) || await db.Subjects.SingleOrDefaultAsync(s => s.Id == id, ct) is not { } subject)
            return Result<SubjectDetailResponse>.Failure(SubjectNotFound());
        if (subject.Status == status)
            return Result<SubjectDetailResponse>.Failure(new AppError(ErrorCodes.SubjectStatusUnchanged,
                status == SubjectStatus.Archived ? "The subject is already archived." : "The subject is already active."));

        var now = clock.UtcNow;
        subject.Status = status;
        subject.ArchivedAt = status == SubjectStatus.Archived ? now : null;
        subject.UpdatedAt = now;
        audit.Stage(status == SubjectStatus.Archived ? AuditActions.ArchiveSubject : AuditActions.RestoreSubject, "subject", subject.Id.ToString(), null);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Admin {AdminId} {Change} subject {SubjectId}.", currentUser.UserId,
            status == SubjectStatus.Archived ? "archived" : "restored", subject.Id);
        return await GetSubjectAsync(subjectId, ct);
    }

    // A subject that exams belong to is never deleted (409 subject_in_use). Its enrolments go with it, and its groups
    // stay without a subject.
    public async Task<Result<bool>> DeleteSubjectAsync(string subjectId, CancellationToken ct)
    {
        if (!Guid.TryParse(subjectId, out var id) || !await db.Subjects.AnyAsync(s => s.Id == id, ct))
            return Result<bool>.Failure(SubjectNotFound());
        if (await db.Exams.AnyAsync(e => e.SubjectId == id, ct))
            return Result<bool>.Failure(new AppError(ErrorCodes.SubjectInUse, "The subject has exams and cannot be deleted."));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var groups = await db.Groups.Where(g => g.SubjectId == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.SubjectId, (Guid?)null), ct);
        var instructors = await db.SubjectInstructors.Where(x => x.SubjectId == id).ExecuteDeleteAsync(ct);
        var students = await db.SubjectStudents.Where(x => x.SubjectId == id).ExecuteDeleteAsync(ct);
        await db.Subjects.Where(s => s.Id == id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync(AuditActions.DeleteSubject, "subject", id.ToString(),
            $"instructors={instructors};students={students};groups_unlinked={groups}", ct);
        await transaction.CommitAsync(ct);
        return Result<bool>.Success(true);
    }

    public Task<Result<MembersResult>> AddSubjectInstructorsAsync(string subjectId, MembersRequest request, CancellationToken ct) =>
        AddMembersAsync(subjectId, request, RoleNames.Instructor, isSubject: true, ct);

    public Task<Result<MembersResult>> AddSubjectStudentsAsync(string subjectId, MembersRequest request, CancellationToken ct) =>
        AddMembersAsync(subjectId, request, RoleNames.Student, isSubject: true, ct);

    // Removing an instructor ends their access to the course's exams at once (Q17, U-20). The responsible instructor can't
    // be removed until a replacement is assigned (409 responsible_instructor_required; PUT responsible-instructor first).
    // A removed co-instructor's exams in the course move to the responsible instructor (U-21); their creator and audit
    // history are unchanged. A course left with exactly one instructor and no responsible one gets that instructor as
    // responsible first, so the exams move to them.
    public async Task<Result<bool>> RemoveSubjectMemberAsync(string subjectId, string userId, bool instructor, CancellationToken ct)
    {
        if (!Guid.TryParse(subjectId, out var id) || !await db.Subjects.AnyAsync(s => s.Id == id, ct))
            return Result<bool>.Failure(SubjectNotFound());
        if (!instructor)
        {
            var removedStudent = Guid.TryParse(userId, out var studentId)
                ? await db.SubjectStudents.Where(x => x.SubjectId == id && x.StudentId == studentId).ExecuteDeleteAsync(ct)
                : 0;
            if (removedStudent == 0)
                return Result<bool>.Failure(AccountNotFound());
            await audit.WriteAsync(AuditActions.RemoveSubjectMember, "subject", id.ToString(), MemberDetail(false, studentId), ct);
            return Result<bool>.Success(true);
        }

        if (!Guid.TryParse(userId, out var uid))
            return Result<bool>.Failure(AccountNotFound());

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The course row lock keeps this in order with a change of the responsible instructor.
        var now = clock.UtcNow;
        await db.Subjects.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, now), ct);
        var responsible = await db.Subjects.Where(s => s.Id == id).Select(s => s.ResponsibleInstructorId).SingleAsync(ct);
        if (responsible == uid)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<bool>.Failure(new AppError(ErrorCodes.ResponsibleInstructorRequired,
                "This instructor is responsible for the course. Assign another responsible instructor before removing them."));
        }

        var removed = await db.SubjectInstructors.Where(x => x.SubjectId == id && x.InstructorId == uid).ExecuteDeleteAsync(ct);
        if (removed == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<bool>.Failure(AccountNotFound());
        }

        audit.Stage(AuditActions.RemoveSubjectMember, "subject", id.ToString(), MemberDetail(true, uid));
        await db.SaveChangesAsync(ct);
        await FillResponsibleInstructorsAsync([id], ct);
        if (await db.Subjects.Where(s => s.Id == id).Select(s => s.ResponsibleInstructorId).SingleAsync(ct) is { } newOwner)
            await TransferOwnedExamsAsync(id, uid, newOwner, "removed_from_course", ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result<bool>.Success(true);
    }

    // U-21: the exams of a course owned by one instructor get another owner, with one audit entry per exam (staged, for the
    // caller's save; the actor is the caller). Exam.InstructorId (the creator), attempts, results and earlier audit
    // entries are not changed.
    private async Task<int> TransferOwnedExamsAsync(Guid subjectId, Guid from, Guid to, string reason, CancellationToken ct)
    {
        var examIds = await db.Exams.Where(e => e.SubjectId == subjectId && e.OwnerId == from).Select(e => e.Id).ToListAsync(ct);
        if (examIds.Count == 0)
            return 0;
        await db.Exams.Where(e => examIds.Contains(e.Id)).ExecuteUpdateAsync(s => s.SetProperty(e => e.OwnerId, to), ct);
        foreach (var examId in examIds)
            audit.Stage(AuditActions.ChangeExamOwner, "exam", examId.ToString(), $"from={from};to={to};subject={subjectId};reason={reason}");
        return examIds.Count;
    }

    // PUT /api/admin/subjects/{id}/responsible-instructor (Phase 10, Q17). Makes an Active or pending instructor the
    // course's responsible instructor, adding them to the course if needed; they have access to its exams and results at
    // once, because access follows the course (InstructorExamScope). The former responsible instructor is removed from the
    // course, losing access, and the exams they own in it move to the new one (U-21), unless keepFormerAsCoInstructor is
    // true: then they stay as a co-instructor and keep their exams. Exams keep their creator, and attempts, results and
    // audit history are unchanged. Allowed on an archived course too, so a former instructor can always be replaced.
    // 409 when nothing would change.
    public async Task<Result<SubjectDetailResponse>> SetResponsibleInstructorAsync(string subjectId, ResponsibleInstructorRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(subjectId, out var id) || !await db.Subjects.AnyAsync(s => s.Id == id, ct))
            return Result<SubjectDetailResponse>.Failure(SubjectNotFound());
        if (!Guid.TryParse(request.InstructorId, out var instructorId)
            || !await (from user in db.Users
                       join userRole in db.UserRoles on user.Id equals userRole.UserId
                       join r in db.Roles on userRole.RoleId equals r.Id
                       where user.Id == instructorId && r.Name == RoleNames.Instructor && user.AccountStatus != AccountStatus.Deactivated
                       select user.Id).AnyAsync(ct))
            return Result<SubjectDetailResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["instructorId"] = ["Choose an instructor account that is active or waiting for activation."] }));

        var now = clock.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The row lock keeps two changes of the same course in order.
        await db.Subjects.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, now), ct);
        var subject = await db.Subjects.SingleAsync(s => s.Id == id, ct);
        var former = subject.ResponsibleInstructorId;
        if (former == instructorId)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<SubjectDetailResponse>.Failure(new AppError(ErrorCodes.ResponsibleInstructorUnchanged,
                "This instructor is already responsible for the course."));
        }

        if (!await db.SubjectInstructors.AnyAsync(x => x.SubjectId == id && x.InstructorId == instructorId, ct))
        {
            db.SubjectInstructors.Add(new SubjectInstructor { SubjectId = id, InstructorId = instructorId, AssignedAt = now });
            audit.Stage(AuditActions.AddSubjectMember, "subject", id.ToString(), MemberDetail(true, instructorId));
        }

        subject.ResponsibleInstructorId = instructorId;
        subject.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        var keepFormer = request.KeepFormerAsCoInstructor == true;
        var transferred = 0;
        if (former is { } formerId && !keepFormer)
        {
            await db.SubjectInstructors.Where(x => x.SubjectId == id && x.InstructorId == formerId).ExecuteDeleteAsync(ct);
            audit.Stage(AuditActions.RemoveSubjectMember, "subject", id.ToString(), MemberDetail(true, formerId) + ";reason=replaced_as_responsible");
            transferred = await TransferOwnedExamsAsync(id, formerId, instructorId, "replaced_as_responsible", ct);
        }

        audit.Stage(AuditActions.ChangeResponsibleInstructor, "subject", id.ToString(),
            $"from={former?.ToString() ?? "none"};to={instructorId};former_kept={(former is null ? "n/a" : keepFormer ? "true" : "false")};exams_transferred={transferred}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        logger.LogInformation("Admin {AdminId} made instructor {InstructorId} responsible for subject {SubjectId}.", currentUser.UserId, instructorId, id);
        return await GetSubjectAsync(id.ToString(), ct);
    }

    // GET /api/subjects/{id}/students (Phase 10, C5): the active students enrolled in one of the instructor's courses,
    // optionally filtered by name or email. Another course is 404 subject_not_found.
    public async Task<Result<PageResponse<PersonResponse>>> ListCourseStudentsAsync(string subjectId, AcademicListQuery query, CancellationToken ct)
    {
        if (await Invalid(listValidator, query, ct) is { } invalid)
            return Result<PageResponse<PersonResponse>>.Failure(invalid);
        var me = currentUser.UserId;
        if (!Guid.TryParse(subjectId, out var id) || !await db.SubjectInstructors.AnyAsync(x => x.SubjectId == id && x.InstructorId == me, ct))
            return Result<PageResponse<PersonResponse>>.Failure(SubjectNotFound());

        var people = db.Users.AsNoTracking().Where(u => u.AccountStatus == AccountStatus.Active
            && db.SubjectStudents.Any(s => s.SubjectId == id && s.StudentId == u.Id));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            var upper = search.ToUpperInvariant();
            people = people.Where(u => u.FullName.Contains(search) || u.NormalizedEmail!.Contains(upper));
        }

        var (page, size) = Paging(query);
        var total = await people.CountAsync(ct);
        var items = await people.OrderBy(u => u.FullName).ThenBy(u => u.Id).Skip((page - 1) * size).Take(size)
            .Select(u => new PersonResponse(u.Id, u.FullName, u.Email!)).ToListAsync(ct);
        return Result<PageResponse<PersonResponse>>.Success(new(items, page, size, total));
    }

    // Adds an instructor to courses while their account is created (TL-A), staging the rows and audit entries for the
    // caller's save. Call FillResponsibleInstructorsAsync after saving.
    internal void StageInstructorCourses(Guid instructorId, IEnumerable<Guid> subjectIds)
    {
        var now = clock.UtcNow;
        foreach (var subjectId in subjectIds.Distinct())
        {
            db.SubjectInstructors.Add(new SubjectInstructor { SubjectId = subjectId, InstructorId = instructorId, AssignedAt = now });
            audit.Stage(AuditActions.AddSubjectMember, "subject", subjectId.ToString(), MemberDetail(true, instructorId));
        }
    }

    // TL-C: a course with no responsible instructor and exactly one instructor gets that instructor as responsible (the
    // same rule as the migration's data step). A course with several instructors waits for the Admin to choose. Audited.
    internal async Task FillResponsibleInstructorsAsync(IReadOnlyCollection<Guid> subjectIds, CancellationToken ct)
    {
        var subjects = await db.Subjects.Where(s => subjectIds.Contains(s.Id) && s.ResponsibleInstructorId == null
            && db.SubjectInstructors.Count(i => i.SubjectId == s.Id) == 1).ToListAsync(ct);
        if (subjects.Count == 0)
            return;

        var ids = subjects.Select(s => s.Id).ToList();
        var only = await db.SubjectInstructors.Where(i => ids.Contains(i.SubjectId)).ToDictionaryAsync(i => i.SubjectId, i => i.InstructorId, ct);
        var now = clock.UtcNow;
        foreach (var subject in subjects)
        {
            if (!only.TryGetValue(subject.Id, out var instructorId))
                continue;
            subject.ResponsibleInstructorId = instructorId;
            subject.UpdatedAt = now;
            audit.Stage(AuditActions.ChangeResponsibleInstructor, "subject", subject.Id.ToString(), $"from=none;to={instructorId};reason=only_instructor");
        }

        await db.SaveChangesAsync(ct);
    }

    // ---- Groups (Admin) ----

    public async Task<Result<PageResponse<GroupSummaryResponse>>> ListGroupsAsync(AcademicListQuery query, CancellationToken ct, bool onlyMine = false)
    {
        if (await Invalid(listValidator, query, ct) is { } invalid)
            return Result<PageResponse<GroupSummaryResponse>>.Failure(invalid);

        var groups = db.Groups.AsNoTracking();
        if (onlyMine)
        {
            var me = currentUser.UserId;
            groups = groups.Where(g => db.GroupInstructors.Any(x => x.GroupId == g.Id && x.InstructorId == me));
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            groups = groups.Where(g => g.Name.Contains(search));
        }

        var (page, size) = Paging(query);
        var total = await groups.CountAsync(ct);
        var items = await groups.OrderBy(g => g.Name).ThenBy(g => g.Id).Skip((page - 1) * size).Take(size)
            .Select(g => new GroupSummaryResponse(g.Id, g.Name, g.SubjectId,
                db.Subjects.Where(s => s.Id == g.SubjectId).Select(s => s.Name).FirstOrDefault(),
                db.GroupInstructors.Count(x => x.GroupId == g.Id), db.GroupStudents.Count(x => x.GroupId == g.Id), g.CreatedAt))
            .ToListAsync(ct);
        return Result<PageResponse<GroupSummaryResponse>>.Success(new(items, page, size, total));
    }

    // Admins read any group; an instructor only a group they are assigned to (others are 404).
    public async Task<Result<GroupDetailResponse>> GetGroupAsync(string groupId, CancellationToken ct)
    {
        if (!Guid.TryParse(groupId, out var id) || !await CanSeeGroupAsync(id, ct)
            || await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct) is not { } group)
            return Result<GroupDetailResponse>.Failure(GroupNotFound());

        var subjectName = group.SubjectId is null ? null
            : await db.Subjects.Where(s => s.Id == group.SubjectId).Select(s => s.Name).FirstOrDefaultAsync(ct);
        var instructors = await People(db.GroupInstructors.Where(x => x.GroupId == id).Select(x => x.InstructorId), ct);
        var students = await People(db.GroupStudents.Where(x => x.GroupId == id).Select(x => x.StudentId), ct);
        return Result<GroupDetailResponse>.Success(new(group.Id, group.Name, group.SubjectId, subjectName, group.CreatedAt, instructors, students));
    }

    public async Task<Result<GroupDetailResponse>> CreateGroupAsync(GroupRequest request, CancellationToken ct)
    {
        if (await Invalid(groupValidator, request, ct) is { } invalid)
            return Result<GroupDetailResponse>.Failure(invalid);
        var subjectId = string.IsNullOrWhiteSpace(request.SubjectId) ? (Guid?)null : Guid.Parse(request.SubjectId);
        var subjectStatus = subjectId is null ? null : await SubjectStatusAsync(subjectId.Value, ct);
        if (subjectId is not null && subjectStatus is null)
            return Result<GroupDetailResponse>.Failure(SubjectNotFound());
        if (subjectStatus == SubjectStatus.Archived)
            return Result<GroupDetailResponse>.Failure(SubjectArchived());

        var group = new StudyGroup { Id = Guid.NewGuid(), Name = request.Name!.Trim(), SubjectId = subjectId, CreatedAt = clock.UtcNow };
        db.Groups.Add(group);
        audit.Stage(AuditActions.CreateGroup, "group", group.Id.ToString(), subjectId is null ? null : $"subject={subjectId}");
        await db.SaveChangesAsync(ct);
        return await GetGroupAsync(group.Id.ToString(), ct);
    }

    public async Task<Result<GroupDetailResponse>> UpdateGroupAsync(string groupId, GroupRequest request, CancellationToken ct)
    {
        if (await Invalid(groupValidator, request, ct) is { } invalid)
            return Result<GroupDetailResponse>.Failure(invalid);
        if (!Guid.TryParse(groupId, out var id) || await db.Groups.SingleOrDefaultAsync(g => g.Id == id, ct) is not { } group)
            return Result<GroupDetailResponse>.Failure(GroupNotFound());
        var subjectId = string.IsNullOrWhiteSpace(request.SubjectId) ? (Guid?)null : Guid.Parse(request.SubjectId);
        var subjectStatus = subjectId is null ? null : await SubjectStatusAsync(subjectId.Value, ct);
        if (subjectId is not null && subjectStatus is null)
            return Result<GroupDetailResponse>.Failure(SubjectNotFound());
        // A group already linked to a subject that was archived keeps it; it cannot be newly linked to an archived one.
        if (subjectId is not null && subjectId != group.SubjectId && subjectStatus == SubjectStatus.Archived)
            return Result<GroupDetailResponse>.Failure(SubjectArchived());

        group.Name = request.Name!.Trim();
        group.SubjectId = subjectId;
        audit.Stage(AuditActions.UpdateGroup, "group", group.Id.ToString(), subjectId is null ? null : $"subject={subjectId}");
        await db.SaveChangesAsync(ct);
        return await GetGroupAsync(groupId, ct);
    }

    // Exam assignments to the group and its memberships go with it; exams themselves are untouched.
    public async Task<Result<bool>> DeleteGroupAsync(string groupId, CancellationToken ct)
    {
        if (!Guid.TryParse(groupId, out var id) || !await db.Groups.AnyAsync(g => g.Id == id, ct))
            return Result<bool>.Failure(GroupNotFound());

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.ExamGroupAssignments.Where(x => x.GroupId == id).ExecuteDeleteAsync(ct);
        await db.GroupInstructors.Where(x => x.GroupId == id).ExecuteDeleteAsync(ct);
        var students = await db.GroupStudents.Where(x => x.GroupId == id).ExecuteDeleteAsync(ct);
        await db.Groups.Where(g => g.Id == id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync(AuditActions.DeleteGroup, "group", id.ToString(), $"students={students}", ct);
        await transaction.CommitAsync(ct);
        return Result<bool>.Success(true);
    }

    public Task<Result<MembersResult>> AddGroupInstructorsAsync(string groupId, MembersRequest request, CancellationToken ct) =>
        AddMembersAsync(groupId, request, RoleNames.Instructor, isSubject: false, ct);

    // Admins, and instructors assigned to the group.
    public async Task<Result<MembersResult>> AddGroupStudentsAsync(string groupId, MembersRequest request, CancellationToken ct)
    {
        if (Guid.TryParse(groupId, out var id) && !await CanSeeGroupAsync(id, ct))
            return Result<MembersResult>.Failure(GroupNotFound());
        return await AddMembersAsync(groupId, request, RoleNames.Student, isSubject: false, ct);
    }

    public async Task<Result<bool>> RemoveGroupMemberAsync(string groupId, string userId, bool instructor, CancellationToken ct)
    {
        if (!Guid.TryParse(groupId, out var id) || !await CanSeeGroupAsync(id, ct) || !await db.Groups.AnyAsync(g => g.Id == id, ct))
            return Result<bool>.Failure(GroupNotFound());
        if (instructor && currentUser.Role != RoleNames.Admin)
            return Result<bool>.Failure(GroupNotFound());
        var removed = Guid.TryParse(userId, out var uid)
            ? instructor
                ? await db.GroupInstructors.Where(x => x.GroupId == id && x.InstructorId == uid).ExecuteDeleteAsync(ct)
                : await db.GroupStudents.Where(x => x.GroupId == id && x.StudentId == uid).ExecuteDeleteAsync(ct)
            : 0;
        if (removed == 0)
            return Result<bool>.Failure(AccountNotFound());

        await audit.WriteAsync(AuditActions.RemoveGroupMember, "group", id.ToString(), MemberDetail(instructor, uid), ct);
        return Result<bool>.Success(true);
    }

    // ---- Reads for every role ----

    // GET /api/subjects: Admin all subjects, Instructor the subjects they teach, Student the subjects they are enrolled in.
    public async Task<IReadOnlyList<SubjectOptionResponse>> ListMySubjectsAsync(CancellationToken ct)
    {
        var me = currentUser.UserId;
        var subjects = db.Subjects.AsNoTracking();
        subjects = currentUser.Role switch
        {
            RoleNames.Admin => subjects,
            RoleNames.Instructor => subjects.Where(s => db.SubjectInstructors.Any(x => x.SubjectId == s.Id && x.InstructorId == me)),
            _ => subjects.Where(s => db.SubjectStudents.Any(x => x.SubjectId == s.Id && x.StudentId == me)),
        };
        var rows = await subjects.OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.Code, s.Status, s.ResponsibleInstructorId }).ToListAsync(ct);
        var instructor = currentUser.Role == RoleNames.Instructor;
        return [.. rows.Select(s => new SubjectOptionResponse(s.Id, s.Name, s.Code, s.Status.ToString(),
            instructor ? s.ResponsibleInstructorId == me : null))];
    }

    // GET /api/instructor/students: the students an instructor may assign exams to (enrolled in a subject they teach or
    // members of a group they are assigned to), optionally filtered by name or email.
    public async Task<Result<PageResponse<PersonResponse>>> ListStudentsInScopeAsync(AcademicListQuery query, CancellationToken ct)
    {
        if (await Invalid(listValidator, query, ct) is { } invalid)
            return Result<PageResponse<PersonResponse>>.Failure(invalid);

        var students = StudentsInScopeOf(currentUser.UserId);
        var people = db.Users.AsNoTracking().Where(u => students.Contains(u.Id) && u.AccountStatus == AccountStatus.Active);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            var upper = search.ToUpperInvariant();
            people = people.Where(u => u.FullName.Contains(search) || u.NormalizedEmail!.Contains(upper));
        }

        var (page, size) = Paging(query);
        var total = await people.CountAsync(ct);
        var items = await people.OrderBy(u => u.FullName).ThenBy(u => u.Id).Skip((page - 1) * size).Take(size)
            .Select(u => new PersonResponse(u.Id, u.FullName, u.Email!)).ToListAsync(ct);
        return Result<PageResponse<PersonResponse>>.Success(new(items, page, size, total));
    }

    // Students in an instructor's scope, as a query for other services (exam assignment).
    public IQueryable<Guid> StudentsInScopeOf(Guid instructorId) =>
        db.SubjectStudents.Where(s => db.SubjectInstructors.Any(i => i.SubjectId == s.SubjectId && i.InstructorId == instructorId)).Select(s => s.StudentId)
            .Union(db.GroupStudents.Where(g => db.GroupInstructors.Any(i => i.GroupId == g.GroupId && i.InstructorId == instructorId)).Select(g => g.StudentId));

    // ---- Helpers ----

    private async Task<Result<MembersResult>> AddMembersAsync(string containerId, MembersRequest request, string role, bool isSubject, CancellationToken ct)
    {
        if (!Guid.TryParse(containerId, out var id)
            || !(isSubject ? await db.Subjects.AnyAsync(s => s.Id == id, ct) : await db.Groups.AnyAsync(g => g.Id == id, ct)))
            return Result<MembersResult>.Failure(isSubject ? SubjectNotFound() : GroupNotFound());
        if (await Invalid(membersValidator, request, ct) is { } invalid)
            return Result<MembersResult>.Failure(invalid);
        if (isSubject && await SubjectStatusAsync(id, ct) == SubjectStatus.Archived)
            return Result<MembersResult>.Failure(SubjectArchived());

        var ids = request.UserIds!.Select(x => Guid.Parse(x!)).Distinct().ToList();
        var valid = await (from user in db.Users
                           join userRole in db.UserRoles on user.Id equals userRole.UserId
                           join r in db.Roles on userRole.RoleId equals r.Id
                           where ids.Contains(user.Id) && r.Name == role
                           select user.Id).ToListAsync(ct);
        if (valid.Count != ids.Count)
        {
            var label = role == RoleNames.Student ? "student" : "instructor";
            return Result<MembersResult>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["userIds"] = [$"Every id must belong to an existing {label} account."] }));
        }

        List<Guid> existing = (isSubject, role) switch
        {
            (true, RoleNames.Instructor) => await db.SubjectInstructors.Where(x => x.SubjectId == id && ids.Contains(x.InstructorId)).Select(x => x.InstructorId).ToListAsync(ct),
            (true, _) => await db.SubjectStudents.Where(x => x.SubjectId == id && ids.Contains(x.StudentId)).Select(x => x.StudentId).ToListAsync(ct),
            (false, RoleNames.Instructor) => await db.GroupInstructors.Where(x => x.GroupId == id && ids.Contains(x.InstructorId)).Select(x => x.InstructorId).ToListAsync(ct),
            _ => await db.GroupStudents.Where(x => x.GroupId == id && ids.Contains(x.StudentId)).Select(x => x.StudentId).ToListAsync(ct),
        };

        var now = clock.UtcNow;
        foreach (var userId in ids.Except(existing))
        {
            audit.Stage(isSubject ? AuditActions.AddSubjectMember : AuditActions.AddGroupMember, isSubject ? "subject" : "group",
                id.ToString(), MemberDetail(role == RoleNames.Instructor, userId));
            switch (isSubject, role)
            {
                case (true, RoleNames.Instructor): db.SubjectInstructors.Add(new SubjectInstructor { SubjectId = id, InstructorId = userId, AssignedAt = now }); break;
                case (true, _): db.SubjectStudents.Add(new SubjectStudent { SubjectId = id, StudentId = userId, AssignedAt = now }); break;
                case (false, RoleNames.Instructor): db.GroupInstructors.Add(new GroupInstructor { GroupId = id, InstructorId = userId, AssignedAt = now }); break;
                default: db.GroupStudents.Add(new GroupStudent { GroupId = id, StudentId = userId, AssignedAt = now }); break;
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent request added the same member; the unique key kept it single. Report it as already assigned.
            return Result<MembersResult>.Success(new MembersResult(0, ids.Count));
        }

        if (isSubject && role == RoleNames.Instructor)
            await FillResponsibleInstructorsAsync([id], ct);
        // Phase 12 (Q14): newly enrolled students get the course's published exams and their notification.
        if (isSubject && role == RoleNames.Student)
            await courseExams.StudentsEnrolledAsync(id, ids.Except(existing).ToList());

        return Result<MembersResult>.Success(new MembersResult(ids.Count - existing.Count, existing.Count));
    }

    private async Task<bool> CanSeeGroupAsync(Guid groupId, CancellationToken ct) =>
        currentUser.Role == RoleNames.Admin
        || (currentUser.Role == RoleNames.Instructor
            && await db.GroupInstructors.AnyAsync(x => x.GroupId == groupId && x.InstructorId == currentUser.UserId, ct));

    private async Task<IReadOnlyList<PersonResponse>> People(IQueryable<Guid> ids, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).OrderBy(u => u.FullName)
            .Select(u => new PersonResponse(u.Id, u.FullName, u.Email!)).ToListAsync(ct);

    // Null when the subject does not exist.
    private async Task<SubjectStatus?> SubjectStatusAsync(Guid subjectId, CancellationToken ct) =>
        await db.Subjects.Where(s => s.Id == subjectId).Select(s => (SubjectStatus?)s.Status).SingleOrDefaultAsync(ct);

    private static string MemberDetail(bool instructor, Guid userId) => instructor ? $"instructor={userId}" : $"student={userId}";

    private Task<bool> DuplicateSubjectAsync(string name, string? code, Guid? exceptId, CancellationToken ct) =>
        db.Subjects.AnyAsync(s => s.Id != exceptId && (s.Name == name || (code != null && s.Code == code)), ct);

    private static (int Page, int Size) Paging(AcademicListQuery query) =>
        (query.Page ?? 1, query.PageSize ?? AcademicListQuery.DefaultPageSize);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<AppError?> Invalid<T>(IValidator<T> validator, T request, CancellationToken ct)
    {
        var errors = (await validator.ValidateAsync(request, ct)).Errors
            .GroupBy(e => e.PropertyName).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        return errors.Count > 0 ? new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors) : null;
    }

    private static AppError SubjectNotFound() => new(ErrorCodes.SubjectNotFound, "The subject was not found.");
    private static AppError GroupNotFound() => new(ErrorCodes.GroupNotFound, "The group was not found.");
    private static AppError AccountNotFound() => new(ErrorCodes.AccountNotFound, "The account was not found.");
    private static AppError SubjectArchived() =>
        new(ErrorCodes.SubjectArchived, "The subject is archived. Restore it before adding members, exams or imports.");
    private static AppError DuplicateSubject() => new(ErrorCodes.DuplicateSubject, "A subject with this name or code already exists.");
}
