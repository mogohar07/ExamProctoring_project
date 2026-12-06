using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.Infrastructure.Persistence.Migrations;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Phase 10 (Q8, Q17, C2, C5, K11): every current instructor of a course (responsible or co-instructor) manages the
// course's exams and results; changing the responsible instructor moves that access; exams with no course stay with their
// creator; the instructor's per-course student list.
[Collection(ApiCollection.Name)]
public sealed class CourseInstructorsTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Co-instructors ----

    [Fact]
    public async Task CoInstructor_ManagesAnotherInstructorsCourseExam_AndANonMemberSeesNothing()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, ownerToken) = await InstructorAsync();
        var (co, coToken) = await InstructorAsync();
        var (_, outsiderToken) = await InstructorAsync();
        var course = await CourseAsync(admin, owner.Id);
        await AddInstructorAsync(admin, course, co.Id);
        var exam = await CreateExamAsync(ownerToken, course);

        // View, list, edit and grading pages.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", coToken)).StatusCode);
        Assert.Contains(exam, await ListedExamsAsync(coToken));
        var edited = await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", coToken, new { subjectId = course, instructions = "Edited by the co-instructor" });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}/attempts", coToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}/assignments", coToken)).StatusCode);

        // The creator stays the exam's creator.
        Assert.Equal(owner.Id, await ExamCreatorAsync(exam));

        // A non-member gets 404 everywhere.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", outsiderToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}/attempts", outsiderToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", outsiderToken, new { instructions = "x" })).StatusCode);
        Assert.DoesNotContain(exam, await ListedExamsAsync(outsiderToken));

        // Admins still have no exam access.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", admin)).StatusCode);
    }

    [Fact]
    public async Task AnExamWithNoCourse_IsManagedOnlyByItsCreator()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, ownerToken) = await InstructorAsync();
        var (co, coToken) = await InstructorAsync();
        await CourseAsync(admin, owner.Id, co.Id);
        var exam = await CreateExamAsync(ownerToken, null);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", ownerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", coToken)).StatusCode);
        Assert.Equal([owner.Id], await InstructorsOfAsync(exam));
    }

    [Fact]
    public async Task GradingNeededRecipients_AreEveryCurrentCourseInstructor()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, ownerToken) = await InstructorAsync();
        var (co, _) = await InstructorAsync();
        var course = await CourseAsync(admin, owner.Id, co.Id);
        var exam = await CreateExamAsync(ownerToken, course);

        Assert.Equal(new[] { owner.Id, co.Id }.Order(), (await InstructorsOfAsync(exam)).Order());

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{course}/instructors/{co.Id}", admin)).StatusCode);
        Assert.Equal([owner.Id], await InstructorsOfAsync(exam));
    }

    [Fact]
    public async Task ARemovedCoInstructor_LosesAccess()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, ownerToken) = await InstructorAsync();
        var (co, coToken) = await InstructorAsync();
        var course = await CourseAsync(admin, owner.Id, co.Id);
        var exam = await CreateExamAsync(ownerToken, course);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", coToken)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{course}/instructors/{co.Id}", admin)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", coToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", ownerToken)).StatusCode);
    }

    // ---- Responsible instructor ----

    [Fact]
    public async Task TheFirstInstructorOfACourse_BecomesResponsible_AndIsShownAsSuch()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (first, firstToken) = await InstructorAsync();
        var (second, secondToken) = await InstructorAsync();
        var course = await CourseAsync(admin, first.Id);
        await AddInstructorAsync(admin, course, second.Id);

        var detail = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/admin/subjects/{course}", admin))).RootElement;
        Assert.Equal(first.Id, detail.GetProperty("responsibleInstructor").GetProperty("id").GetGuid());
        Assert.Equal(2, detail.GetProperty("instructors").GetArrayLength());

        Assert.True(await IsResponsibleAsync(firstToken, course));
        Assert.False(await IsResponsibleAsync(secondToken, course));
    }

    [Fact]
    public async Task ChangingTheResponsibleInstructor_MovesAccess_KeepsTheExamsCreator_AndIsAudited()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (former, formerToken) = await InstructorAsync();
        var (next, nextToken) = await InstructorAsync();
        var course = await CourseAsync(admin, former.Id);
        var exam = await CreateExamAsync(formerToken, course);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", nextToken)).StatusCode);

        var response = await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", admin, new { instructorId = next.Id });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = (await JsonAsync(response)).RootElement;
        Assert.Equal(next.Id, detail.GetProperty("responsibleInstructor").GetProperty("id").GetGuid());
        Assert.Equal([next.Id], detail.GetProperty("instructors").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        // The former instructor loses management access; the new one has it at once.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", formerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}/attempts", formerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", nextToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}/attempts", nextToken)).StatusCode);

        // Historical data is kept: the exam's creator is unchanged.
        Assert.Equal(former.Id, await ExamCreatorAsync(exam));
        var audit = await AuditForAsync(course);
        // The first is the automatic choice when the course got its only instructor.
        var changes = audit.Where(a => a.Action == AuditActions.ChangeResponsibleInstructor).ToList();
        Assert.Equal(2, changes.Count);
        Assert.Equal($"from=none;to={former.Id};reason=only_instructor", changes[0].Details);
        var change = changes[1];
        Assert.Equal($"from={former.Id};to={next.Id};former_kept=false;exams_transferred=1", change.Details);

        // The former's exam now belongs to the new responsible instructor; its creator is unchanged; the move is audited
        // with the Admin as the actor.
        Assert.Equal(next.Id, await ExamOwnerAsync(exam));
        var moved = Assert.Single(await AuditForExamAsync(exam), a => a.Action == AuditActions.ChangeExamOwner);
        Assert.Equal($"from={former.Id};to={next.Id};subject={course};reason=replaced_as_responsible", moved.Details);
        Assert.Equal(await _api.SeedAdminIdAsync(), moved.ActorId);

        // The same instructor again is 409.
        await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", admin, new { instructorId = next.Id }),
            HttpStatusCode.Conflict, ErrorCodes.ResponsibleInstructorUnchanged);
    }

    [Fact]
    public async Task ResponsibleInstructor_MustBeAnActiveOrPendingInstructor_AndOnlyAdminsChangeIt()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, ownerToken) = await InstructorAsync();
        var course = await CourseAsync(admin, owner.Id);
        var deactivated = await _api.CreateUserAsync(RoleNames.Instructor);
        Assert.Equal(HttpStatusCode.NoContent, (await _api.PostJsonAsync($"/api/admin/accounts/{deactivated.Id}/deactivate", new { reason = "Testing" }, admin)).StatusCode);
        var student = await _api.CreateUserAsync(RoleNames.Student);

        foreach (var target in new object?[] { deactivated.Id, student.Id, Guid.NewGuid(), "nope", null })
        {
            using var problem = await AssertProblemAsync(
                await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", admin, new { instructorId = target }),
                HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("instructorId", out _));
        }

        Assert.Equal(HttpStatusCode.NotFound,
            (await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{Guid.NewGuid()}/responsible-instructor", admin, new { instructorId = owner.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", ownerToken, new { instructorId = owner.Id })).StatusCode);
    }

    [Fact]
    public async Task ChangingTheResponsibleInstructor_IsAllowedOnAnArchivedCourse()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (former, _) = await InstructorAsync();
        var (next, _) = await InstructorAsync();
        var course = await CourseAsync(admin, former.Id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{course}/archive", admin)).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", admin, new { instructorId = next.Id })).StatusCode);
    }

    [Fact]
    public async Task TheResponsibleInstructor_CannotBeRemoved_UntilAReplacementIsAssigned()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (first, _) = await InstructorAsync();
        var (second, _) = await InstructorAsync();
        var course = await CourseAsync(admin, first.Id, second.Id);
        var only = await CourseAsync(admin, first.Id);

        // Refused while others remain, and also when they are the course's only instructor.
        await AssertProblemAsync(await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{course}/instructors/{first.Id}", admin),
            HttpStatusCode.Conflict, ErrorCodes.ResponsibleInstructorRequired);
        await AssertProblemAsync(await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{only}/instructors/{first.Id}", admin),
            HttpStatusCode.Conflict, ErrorCodes.ResponsibleInstructorRequired);
        Assert.True(await IsMemberAsync(course, first.Id));
        Assert.True(await IsMemberAsync(only, first.Id));

        // After a replacement that keeps them as a co-instructor, they can be removed.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", admin,
            new { instructorId = second.Id, keepFormerAsCoInstructor = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{course}/instructors/{first.Id}", admin)).StatusCode);
        Assert.False(await IsMemberAsync(course, first.Id));
    }

    [Fact]
    public async Task ReplacingTheResponsibleInstructor_WithKeepFormer_KeepsThemAsACoInstructor_WithTheirExams()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (former, formerToken) = await InstructorAsync();
        var (next, nextToken) = await InstructorAsync();
        var course = await CourseAsync(admin, former.Id);
        var exam = await CreateExamAsync(formerToken, course);

        var response = await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", admin,
            new { instructorId = next.Id, keepFormerAsCoInstructor = true });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = (await JsonAsync(response)).RootElement;
        Assert.Equal(next.Id, detail.GetProperty("responsibleInstructor").GetProperty("id").GetGuid());
        Assert.Equal(new[] { former.Id, next.Id }.Order(), detail.GetProperty("instructors").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Order());

        // Both manage the exam; the former keeps ownership; nothing is transferred.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", formerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{exam}", nextToken)).StatusCode);
        Assert.Equal(former.Id, await ExamOwnerAsync(exam));
        Assert.DoesNotContain(await AuditForExamAsync(exam), a => a.Action == AuditActions.ChangeExamOwner);
        var change = (await AuditForAsync(course)).Last(a => a.Action == AuditActions.ChangeResponsibleInstructor);
        Assert.Equal($"from={former.Id};to={next.Id};former_kept=true;exams_transferred=0", change.Details);
        Assert.False(await IsResponsibleAsync(formerToken, course));
        Assert.True(await IsResponsibleAsync(nextToken, course));
    }

    [Fact]
    public async Task RemovingACoInstructor_TransfersTheirCourseExamsToTheResponsibleInstructor_KeepingTheCreator()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (responsible, responsibleToken) = await InstructorAsync();
        var (co, coToken) = await InstructorAsync();
        var course = await CourseAsync(admin, responsible.Id, co.Id);
        var other = await CourseAsync(admin, co.Id);
        var courseExam = await CreateExamAsync(coToken, course);
        var otherCourseExam = await CreateExamAsync(coToken, other);
        var noCourseExam = await CreateExamAsync(coToken, null);
        Assert.Equal(co.Id, await ExamOwnerAsync(courseExam));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{course}/instructors/{co.Id}", admin)).StatusCode);

        // Access ends at once; the responsible instructor owns the exam now; the creator is unchanged.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{courseExam}", coToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{courseExam}", responsibleToken)).StatusCode);
        Assert.Equal(responsible.Id, await ExamOwnerAsync(courseExam));
        Assert.Equal(co.Id, await ExamCreatorAsync(courseExam));
        var moved = Assert.Single(await AuditForExamAsync(courseExam), a => a.Action == AuditActions.ChangeExamOwner);
        Assert.Equal($"from={co.Id};to={responsible.Id};subject={course};reason=removed_from_course", moved.Details);
        Assert.Equal(await _api.SeedAdminIdAsync(), moved.ActorId);

        // Their exams elsewhere are untouched.
        Assert.Equal(co.Id, await ExamOwnerAsync(otherCourseExam));
        Assert.Equal(co.Id, await ExamOwnerAsync(noCourseExam));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{otherCourseExam}", coToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/exams/{noCourseExam}", coToken)).StatusCode);
    }

    [Fact]
    public async Task ACoInstructorsActions_AreAuditedWithThemAsTheActor()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, _) = await InstructorAsync();
        var (co, coToken) = await InstructorAsync();
        var course = await CourseAsync(admin, owner.Id, co.Id);
        var exam = await SeedEndedExamAsync(owner.Id, course);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/results/release", coToken)).StatusCode);

        var release = Assert.Single(await AuditForExamAsync(exam), a => a.Action == AuditActions.ReleaseResults);
        Assert.Equal(co.Id, release.ActorId);
        Assert.Equal(owner.Id, await ExamCreatorAsync(exam));
        Assert.Equal(owner.Id, await ExamOwnerAsync(exam));
    }

    [Fact]
    public async Task Admins_GetNoAccessToCourseExamsOrResults()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, _) = await InstructorAsync();
        var course = await CourseAsync(admin, owner.Id);
        var exam = await SeedEndedExamAsync(owner.Id, course);

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, $"/api/exams/{exam}"), (HttpMethod.Get, "/api/exams"), (HttpMethod.Get, $"/api/exams/{exam}/questions"),
            (HttpMethod.Get, $"/api/exams/{exam}/attempts"), (HttpMethod.Get, $"/api/exams/{exam}/report"),
            (HttpMethod.Post, $"/api/exams/{exam}/results/release"), (HttpMethod.Put, $"/api/exams/{exam}/settings"),
        })
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, path, admin, method == HttpMethod.Put ? new { instructions = "x" } : null)).StatusCode);

        // Being made responsible for courses gives the Admin nothing either: only instructors can be chosen.
        await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{course}/responsible-instructor", admin,
            new { instructorId = await _api.SeedAdminIdAsync() }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.Null(await ReleasedAtAsync(exam));
    }

    // ---- Migration backfill (M4) ----

    [Fact]
    public async Task MigrationBackfill_SetsTheOnlyInstructor_AndLeavesCoursesWithNoneOrSeveralEmpty()
    {
        var a = await _api.CreateUserAsync(RoleNames.Instructor);
        var b = await _api.CreateUserAsync(RoleNames.Instructor);
        var now = DateTimeOffset.UtcNow;
        Subject NewCourse(string name, Guid? responsible = null) =>
            new() { Id = Guid.NewGuid(), Name = $"{name} {Guid.NewGuid():N}", CreatedAt = now, UpdatedAt = now, ResponsibleInstructorId = responsible };
        var none = NewCourse("None");
        var one = NewCourse("One");
        var several = NewCourse("Several");
        var alreadySet = NewCourse("Already set", b.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Written directly, as rows that existed before the migration, without the service's automatic choice.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Subjects.AddRange(none, one, several, alreadySet);
            db.SubjectInstructors.AddRange(
                new SubjectInstructor { SubjectId = one.Id, InstructorId = a.Id, AssignedAt = now },
                new SubjectInstructor { SubjectId = several.Id, InstructorId = a.Id, AssignedAt = now },
                new SubjectInstructor { SubjectId = several.Id, InstructorId = b.Id, AssignedAt = now },
                new SubjectInstructor { SubjectId = alreadySet.Id, InstructorId = a.Id, AssignedAt = now });
            await db.SaveChangesAsync(Ct);

            await db.Database.ExecuteSqlRawAsync(AddInstructorActivationAndCourseResponsibility.BackfillResponsibleInstructorsSql, Ct);
            // Running it again changes nothing (the idempotent script may run twice).
            await db.Database.ExecuteSqlRawAsync(AddInstructorActivationAndCourseResponsibility.BackfillResponsibleInstructorsSql, Ct);
        }

        await using var check = factory.Services.CreateAsyncScope();
        var subjects = check.ServiceProvider.GetRequiredService<AppDbContext>().Subjects.AsNoTracking();
        Assert.Null(await subjects.Where(s => s.Id == none.Id).Select(s => s.ResponsibleInstructorId).SingleAsync(Ct));
        Assert.Equal(a.Id, await subjects.Where(s => s.Id == one.Id).Select(s => s.ResponsibleInstructorId).SingleAsync(Ct));
        Assert.Null(await subjects.Where(s => s.Id == several.Id).Select(s => s.ResponsibleInstructorId).SingleAsync(Ct));
        Assert.Equal(b.Id, await subjects.Where(s => s.Id == alreadySet.Id).Select(s => s.ResponsibleInstructorId).SingleAsync(Ct));
        // Every instructor row is kept.
        Assert.Equal(4, await check.ServiceProvider.GetRequiredService<AppDbContext>().SubjectInstructors
            .CountAsync(x => x.SubjectId == one.Id || x.SubjectId == several.Id || x.SubjectId == alreadySet.Id, Ct));
    }

    [Fact]
    public async Task DeletingAResponsibleInstructorsAccount_ClearsTheCourseLink_InsteadOfFailing()
    {
        // FK ON DELETE SET NULL: checked on the schema, because accounts are never deleted through the API.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var action = await db.Database.SqlQueryRaw<string>(
            "SELECT delete_referential_action_desc AS [Value] FROM sys.foreign_keys WHERE name = 'FK_Subjects_AspNetUsers_ResponsibleInstructorId'").SingleAsync(Ct);
        Assert.Equal("SET_NULL", action);
        var ownerAction = await db.Database.SqlQueryRaw<string>(
            "SELECT delete_referential_action_desc AS [Value] FROM sys.foreign_keys WHERE name = 'FK_Exams_AspNetUsers_OwnerId'").SingleAsync(Ct);
        Assert.Equal("NO_ACTION", ownerAction);
    }

    // ---- Per-course student list (C5) ----

    [Fact]
    public async Task CourseStudents_AreListedForItsInstructors_Only()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (owner, ownerToken) = await InstructorAsync();
        var (_, outsiderToken) = await InstructorAsync();
        var course = await CourseAsync(admin, owner.Id);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var other = await _api.CreateUserAsync(RoleNames.Student);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{course}/students", admin, new { userIds = new[] { student.Id, other.Id } })).StatusCode);

        var page = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/subjects/{course}/students", ownerToken))).RootElement;
        Assert.Equal(new[] { student.Id, other.Id }.Order(), page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Order());
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());

        var searched = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/subjects/{course}/students?search={Uri.EscapeDataString(student.Email!)}", ownerToken))).RootElement;
        Assert.Equal(student.Id, Assert.Single(searched.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/subjects/{course}/students", outsiderToken), HttpStatusCode.NotFound, ErrorCodes.SubjectNotFound);
        var studentToken = (await _api.LoginAsync(student)).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"/api/subjects/{course}/students", studentToken)).StatusCode);
    }

    // ---- Helpers ----

    private async Task<(ApplicationUser User, string Token)> InstructorAsync()
    {
        var user = await _api.CreateUserAsync(RoleNames.Instructor);
        return (user, (await _api.LoginAsync(user)).AccessToken);
    }

    private async Task<Guid> CourseAsync(string admin, params Guid[] instructors)
    {
        var created = await SendAsync(HttpMethod.Post, "/api/admin/subjects", admin, new { name = $"Course {Guid.NewGuid():N}" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await JsonAsync(created)).RootElement.GetProperty("id").GetGuid();
        foreach (var instructor in instructors)
            await AddInstructorAsync(admin, id, instructor);
        return id;
    }

    private async Task AddInstructorAsync(string admin, Guid course, Guid instructor) =>
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{course}/instructors", admin, new { userIds = new[] { instructor } })).StatusCode);

    private async Task<Guid> CreateExamAsync(string token, Guid? course)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/exams", token,
            new { title = "Course exam", startsAt = DateTimeOffset.UtcNow.AddDays(2), durationMinutes = 60 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
        if (course is { } subject)
        {
            var settings = await SendAsync(HttpMethod.Put, $"/api/exams/{id}/settings", token, new { subjectId = subject });
            Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
            Assert.Equal(subject, (await JsonAsync(settings)).RootElement.GetProperty("subjectId").GetGuid());
        }
        return id;
    }

    private async Task<List<Guid>> ListedExamsAsync(string token)
    {
        var page = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/exams?pageSize=100", token))).RootElement;
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    private async Task<bool> IsResponsibleAsync(string token, Guid course)
    {
        var items = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/subjects", token))).RootElement.GetProperty("items");
        return items.EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == course).GetProperty("isResponsible").GetBoolean();
    }

    private async Task<Guid> ExamCreatorAsync(Guid exam)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Exams.AsNoTracking().Where(e => e.Id == exam).Select(e => e.InstructorId).SingleAsync(Ct);
    }

    private async Task<Guid> ExamOwnerAsync(Guid exam)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Exams.AsNoTracking().Where(e => e.Id == exam).Select(e => e.OwnerId).SingleAsync(Ct);
    }

    private async Task<DateTimeOffset?> ReleasedAtAsync(Guid exam)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Exams.AsNoTracking().Where(e => e.Id == exam).Select(e => e.ResultsPublishedAt).SingleAsync(Ct);
    }

    private async Task<bool> IsMemberAsync(Guid course, Guid instructor)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().SubjectInstructors.AnyAsync(x => x.SubjectId == course && x.InstructorId == instructor, Ct);
    }

    // A published exam in the course that ended a day ago, with no attempts, so its results can be released.
    private async Task<Guid> SeedEndedExamAsync(Guid creator, Guid course)
    {
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        var exam = new Exam
        {
            Id = Guid.NewGuid(), InstructorId = creator, SubjectId = course, Title = "Ended course exam", StartsAt = start, DurationMinutes = 60,
            WarningLimit = 20, Status = ExamStatus.Published, PublishedAt = start.AddDays(-1),
        };
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Exams.Add(exam);
        await db.SaveChangesAsync(Ct);
        return exam.Id;
    }

    private async Task<List<AuditLogEntry>> AuditForExamAsync(Guid exam)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var id = exam.ToString();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLog.AsNoTracking()
            .Where(a => a.TargetType == "exam" && a.TargetId == id).OrderBy(a => a.Id).ToListAsync(Ct);
    }

    private async Task<List<Guid>> InstructorsOfAsync(Guid exam)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await InstructorExamScope.InstructorsOf(db, exam).ToListAsync(Ct);
    }

    private async Task<List<AuditLogEntry>> AuditForAsync(Guid course)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var id = course.ToString();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLog.AsNoTracking()
            .Where(a => a.TargetType == "subject" && a.TargetId == id).OrderBy(a => a.Id).ToListAsync(Ct);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) }, Ct);
    }

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
