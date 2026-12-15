using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Phase 8: course (subject) details, archiving and the audit of course, group and enrollment changes.
[Collection(ApiCollection.Name)]
public sealed class CourseManagementTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateAndUpdate_StoreAcademicYearSemesterAndUpdatedAt_AndNewCoursesAreActive()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var createdAt = DateTimeOffset.UtcNow.AddSeconds(1);

        HttpResponseMessage created;
        using (factory.Clock.FreezeAt(createdAt))
            created = await SendAsync(HttpMethod.Post, "/api/admin/subjects", admin,
                new { name = UniqueName(), code = UniqueCode(), academicYear = " 2026/2027 ", semester = "Fall" });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var course = (await JsonAsync(created)).RootElement;
        var id = course.GetProperty("id").GetGuid();
        Assert.Equal("2026/2027", course.GetProperty("academicYear").GetString());
        Assert.Equal("Fall", course.GetProperty("semester").GetString());
        Assert.Equal("Active", course.GetProperty("status").GetString());
        Assert.Equal(createdAt, course.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, course.GetProperty("archivedAt").ValueKind);

        // An update that leaves the new fields out keeps them (older clients); an empty value clears one.
        var updatedAt = createdAt.AddMinutes(5);
        HttpResponseMessage kept;
        using (factory.Clock.FreezeAt(updatedAt))
            kept = await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{id}", admin, new { name = UniqueName(), code = (string?)null, description = "Renamed" });
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        var afterKeep = (await JsonAsync(kept)).RootElement;
        Assert.Equal("2026/2027", afterKeep.GetProperty("academicYear").GetString());
        Assert.Equal("Fall", afterKeep.GetProperty("semester").GetString());
        Assert.Equal(updatedAt, afterKeep.GetProperty("updatedAt").GetDateTimeOffset());

        var cleared = await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{id}", admin, new { name = UniqueName(), semester = "" });
        var afterClear = (await JsonAsync(cleared)).RootElement;
        Assert.Equal("2026/2027", afterClear.GetProperty("academicYear").GetString());
        Assert.Equal(JsonValueKind.Null, afterClear.GetProperty("semester").ValueKind);

        // The list shows the same details.
        var list = (await JsonAsync(await _api.GetAsync($"/api/admin/subjects?search={Uri.EscapeDataString(afterClear.GetProperty("name").GetString()!)}", admin)))
            .RootElement.GetProperty("items");
        var row = Assert.Single(list.EnumerateArray());
        Assert.Equal("Active", row.GetProperty("status").GetString());
        Assert.Equal("2026/2027", row.GetProperty("academicYear").GetString());

        var actions = await AuditActionsForAsync("subject", id);
        Assert.Equal([AuditActions.CreateSubject, AuditActions.UpdateSubject, AuditActions.UpdateSubject], actions);
    }

    [Fact]
    public async Task CreateWithAnAcademicYearThatIsTooLong_Returns400_AndCreatesNothing()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var name = UniqueName();

        using (var problem = await AssertProblemAsync(await SendAsync(HttpMethod.Post, "/api/admin/subjects", admin, new { name, academicYear = new string('y', 21) }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("academicYear", out _));

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Subjects.AnyAsync(s => s.Name == name, Ct));
    }

    [Fact]
    public async Task Archive_KeepsMembersAndExams_RefusesNewMembersExamsAndImports_ThenRestoreAllowsThemAgain()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var newStudent = await _api.CreateUserAsync(RoleNames.Student);
        var id = await CourseWithAsync(admin, instructor.Id, student.Id);
        var instructorToken = (await _api.LoginAsync(instructor)).AccessToken;
        var examInCourse = await CreateExamAsync(instructorToken);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{examInCourse}/settings", instructorToken, new { subjectId = id })).StatusCode);

        var archivedAt = DateTimeOffset.UtcNow.AddSeconds(1);
        HttpResponseMessage archived;
        using (factory.Clock.FreezeAt(archivedAt))
            archived = await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/archive", admin);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        var course = (await JsonAsync(archived)).RootElement;
        Assert.Equal("Archived", course.GetProperty("status").GetString());
        Assert.Equal(archivedAt, course.GetProperty("archivedAt").GetDateTimeOffset());
        Assert.Equal(archivedAt, course.GetProperty("updatedAt").GetDateTimeOffset());
        // Members stay.
        Assert.Single(course.GetProperty("instructors").EnumerateArray());
        Assert.Single(course.GetProperty("students").EnumerateArray());

        // Archiving twice is refused.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/archive", admin), HttpStatusCode.Conflict, ErrorCodes.SubjectStatusUnchanged)) { }

        // No new members.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/students", admin, new { userIds = new[] { newStudent.Id } }),
            HttpStatusCode.Conflict, ErrorCodes.SubjectArchived)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/instructors", admin, new { userIds = new[] { (await _api.CreateUserAsync(RoleNames.Instructor)).Id } }),
            HttpStatusCode.Conflict, ErrorCodes.SubjectArchived)) { }

        // No new exams in it; an exam already in it keeps it and can still be edited.
        var newExam = await CreateExamAsync(instructorToken);
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{newExam}/settings", instructorToken, new { subjectId = id }),
            HttpStatusCode.Conflict, ErrorCodes.SubjectArchived)) { }
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{examInCourse}/settings", instructorToken,
            new { subjectId = id, instructions = "Still editable" })).StatusCode);

        // No imports into it.
        using (var problem = await AssertProblemAsync(await PostImportPreviewAsync(admin, id), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.Equal("The subject is archived. Restore it before importing students into it.",
                problem.RootElement.GetProperty("errors").GetProperty("subjectId")[0].GetString());

        // Groups cannot be newly linked to it.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, "/api/admin/groups", admin, new { name = "Section A", subjectId = id }),
            HttpStatusCode.Conflict, ErrorCodes.SubjectArchived)) { }

        // Every role still sees it, with its status; the filter separates archived from active courses.
        var mine = (await JsonAsync(await _api.GetAsync("/api/subjects", instructorToken))).RootElement.GetProperty("items");
        Assert.Equal("Archived", mine.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id).GetProperty("status").GetString());
        var archivedList = (await JsonAsync(await _api.GetAsync("/api/admin/subjects?status=archived&pageSize=100", admin))).RootElement.GetProperty("items");
        Assert.Contains(archivedList.EnumerateArray(), s => s.GetProperty("id").GetGuid() == id);
        Assert.All(archivedList.EnumerateArray(), s => Assert.Equal("Archived", s.GetProperty("status").GetString()));
        var activeList = (await JsonAsync(await _api.GetAsync("/api/admin/subjects?status=Active&pageSize=100", admin))).RootElement.GetProperty("items");
        Assert.DoesNotContain(activeList.EnumerateArray(), s => s.GetProperty("id").GetGuid() == id);
        using (await AssertProblemAsync(await _api.GetAsync("/api/admin/subjects?status=Deleted", admin), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        // Restore: members can be added again.
        var restored = await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/restore", admin);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var active = (await JsonAsync(restored)).RootElement;
        Assert.Equal("Active", active.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, active.GetProperty("archivedAt").ValueKind);
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/restore", admin), HttpStatusCode.Conflict, ErrorCodes.SubjectStatusUnchanged)) { }
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/students", admin, new { userIds = new[] { newStudent.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{newExam}/settings", instructorToken, new { subjectId = id })).StatusCode);

        var actions = await AuditActionsForAsync("subject", id);
        Assert.Contains(AuditActions.ArchiveSubject, actions);
        Assert.Contains(AuditActions.RestoreSubject, actions);
    }

    [Fact]
    public async Task ArchiveAndRestore_AreAdminOnly_And404ForAnUnknownCourse()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var id = await CourseWithAsync(admin, instructor.Id, null);
        var instructorToken = (await _api.LoginAsync(instructor)).AccessToken;

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/archive", instructorToken)).StatusCode);
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{Guid.NewGuid()}/archive", admin), HttpStatusCode.NotFound, ErrorCodes.SubjectNotFound)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, "/api/admin/subjects/not-a-guid/restore", admin), HttpStatusCode.NotFound, ErrorCodes.SubjectNotFound)) { }

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(SubjectStatus.Active, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Subjects
            .Where(s => s.Id == id).Select(s => s.Status).SingleAsync(Ct));
    }

    [Fact]
    public async Task EnrollmentAndGroupChanges_AreAudited_OneEntryPerPerson_WithoutNames()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var adminId = await _api.SeedAdminIdAsync();
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var first = await _api.CreateUserAsync(RoleNames.Student);
        var second = await _api.CreateUserAsync(RoleNames.Student);
        var id = await CourseWithAsync(admin, instructor.Id, null);

        // Two new students and one that is already enrolled: two entries.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/students", admin, new { userIds = new[] { first.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/students", admin, new { userIds = new[] { first.Id, second.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{id}/students/{first.Id}", admin)).StatusCode);

        var entries = await AuditEntriesForAsync("subject", id);
        var adds = entries.Where(e => e.Action == AuditActions.AddSubjectMember).Select(e => e.Details).ToList();
        Assert.Equal(3, adds.Count);
        Assert.Contains($"instructor={instructor.Id}", adds);
        Assert.Contains($"student={first.Id}", adds);
        Assert.Contains($"student={second.Id}", adds);
        Assert.Equal($"student={first.Id}", Assert.Single(entries, e => e.Action == AuditActions.RemoveSubjectMember).Details);
        Assert.All(entries, e => Assert.Equal(adminId, e.ActorId));
        Assert.All(entries, e => Assert.DoesNotContain(first.Email!, e.Details ?? string.Empty));

        // Groups: create, update, members by the admin and by the group's instructor, delete.
        var group = await SendAsync(HttpMethod.Post, "/api/admin/groups", admin, new { name = "Section B", subjectId = id });
        Assert.Equal(HttpStatusCode.Created, group.StatusCode);
        var groupId = (await JsonAsync(group)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/admin/groups/{groupId}", admin, new { name = "Section B2", subjectId = id })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/instructors", admin, new { userIds = new[] { instructor.Id } })).StatusCode);
        var instructorToken = (await _api.LoginAsync(instructor)).AccessToken;
        // Instructors cannot add or remove students (only the Admin enrolls them).
        var instructorAdd = await SendAsync(HttpMethod.Post, $"/api/groups/{groupId}/students", instructorToken, new { userIds = new[] { second.Id } });
        Assert.Equal(HttpStatusCode.Forbidden, instructorAdd.StatusCode);
        Assert.Equal("students_managed_by_admin", (await JsonAsync(instructorAdd)).RootElement.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Delete, $"/api/groups/{groupId}/students/{second.Id}", instructorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/students", admin, new { userIds = new[] { second.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/groups/{groupId}/students/{second.Id}", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/groups/{groupId}", admin)).StatusCode);

        var groupEntries = await AuditEntriesForAsync("group", groupId);
        Assert.Equal(
            [AuditActions.CreateGroup, AuditActions.UpdateGroup, AuditActions.AddGroupMember, AuditActions.AddGroupMember,
             AuditActions.RemoveGroupMember, AuditActions.DeleteGroup],
            groupEntries.Select(e => e.Action).ToArray());
        Assert.Equal(adminId, groupEntries.Single(e => e.Action == AuditActions.RemoveGroupMember).ActorId);
        Assert.Equal("students=0", groupEntries.Single(e => e.Action == AuditActions.DeleteGroup).Details);

        // Deleting the course records how many links went with it.
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{id}", admin)).StatusCode);
        Assert.Equal("instructors=1;students=1;groups_unlinked=0",
            (await AuditEntriesForAsync("subject", id)).Single(e => e.Action == AuditActions.DeleteSubject).Details);
    }

    [Fact]
    public async Task RefusedChanges_WriteNoAuditEntry()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var id = await CourseWithAsync(admin, instructor.Id, null);
        var before = (await AuditEntriesForAsync("subject", id)).Count;

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/students", admin, new { userIds = new[] { instructor.Id } }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{id}/students/{Guid.NewGuid()}", admin),
            HttpStatusCode.NotFound, ErrorCodes.AccountNotFound)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/admin/subjects/{id}", admin, new { name = "" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        Assert.Equal(before, (await AuditEntriesForAsync("subject", id)).Count);
    }

    // ---- Helpers ----

    private static string UniqueName() => $"Course {Guid.NewGuid():N}";

    private static string UniqueCode() => $"C{Random.Shared.Next(10000000, 99999999)}";

    private async Task<Guid> CourseWithAsync(string adminToken, Guid instructorId, Guid? studentId)
    {
        var created = await SendAsync(HttpMethod.Post, "/api/admin/subjects", adminToken, new { name = UniqueName() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await JsonAsync(created)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/instructors", adminToken, new { userIds = new[] { instructorId } })).StatusCode);
        if (studentId is { } student)
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/students", adminToken, new { userIds = new[] { student } })).StatusCode);
        return id;
    }

    private async Task<Guid> CreateExamAsync(string token)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/exams", token,
            new { title = "Course test", startsAt = DateTimeOffset.UtcNow.AddDays(2), durationMinutes = 60 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> PostImportPreviewAsync(string token, Guid subjectId)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(XlsxBuilder.Build(["Full name", "Email"], ["Student", $"s.{Guid.NewGuid():N}@example.com"]));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(file, "file", "students.xlsx");
        form.Add(new StringContent(subjectId.ToString()), "subjectId");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.PostAsync("/api/admin/students/import/preview", form, Ct);
    }

    private async Task<List<AuditLogEntry>> AuditEntriesForAsync(string targetType, Guid targetId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var id = targetId.ToString();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLog.AsNoTracking()
            .Where(a => a.TargetType == targetType && a.TargetId == id).OrderBy(a => a.Id).ToListAsync(Ct);
    }

    private async Task<string[]> AuditActionsForAsync(string targetType, Guid targetId) =>
        [.. (await AuditEntriesForAsync(targetType, targetId)).Where(a => !a.Action.EndsWith("member", StringComparison.Ordinal)).Select(a => a.Action)];

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) }, Ct);
    }

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
