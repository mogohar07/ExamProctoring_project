using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Exam access chosen by the instructor (2026-12-02): SpecificStudents, SpecificGroups or AllActiveStudents. From Phase 12
// these modes remain only on exams published before Phase 12 (new exams use CourseEnrollment, CourseExamDistributionTests),
// so these tests start from such an exam. No mode means nobody; a published exam cannot lose its whole audience.
[Collection(ApiCollection.Name)]
public sealed class ExamAccessModeTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExamWithNoMode_IsInvisibleToStudents_AndItsAudienceCannotBePicked()
    {
        var (_, token) = await InstructorAsync();
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = await CreatePublishableExamAsync(token);

        // Old data: published with no mode. No student sees it, and the instructor cannot pick an audience for it.
        await SetAsync(exam, e => { e.Status = ExamStatus.Published; e.PublishedAt = DateTimeOffset.UtcNow; e.AccessMode = null; });
        var assignments = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement;
        Assert.Equal(JsonValueKind.Null, assignments.GetProperty("accessMode").ValueKind);
        Assert.False(assignments.GetProperty("openToAllStudents").GetBoolean());
        Assert.Equal(0, assignments.GetProperty("eligibleStudentCount").GetInt32());
        Assert.False(await HasAccessAsync(student, exam));
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "AllActiveStudents" }),
            HttpStatusCode.Conflict, ErrorCodes.ExamAudienceByCourse)) { }
        Assert.False(await HasAccessAsync(student, exam));
    }

    [Fact]
    public async Task SpecificStudents_OnlyDirectlyAssignedStudentsHaveAccess()
    {
        var (instructor, token) = await InstructorAsync();
        var (groupId, groupMember) = await GroupWithMemberAsync(instructor.Id, token);
        var direct = await StudentInScopeAsync(groupId, token);
        var exam = await CreatePublishableExamAsync(token);
        await PublishedBeforePhase12Async(exam, ExamAccessMode.SpecificStudents);

        // Mode kept, nobody selected: refused, because the published exam would have nobody.
        using (var problem = await AssertProblemAsync(
            await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "SpecificStudents", groupIds = new[] { groupId } }),
            HttpStatusCode.Conflict, ErrorCodes.ExamAudienceRequired))
            Assert.Contains("at least one active student", problem.RootElement.GetProperty("detail").GetString());

        // Students listed without accessMode: the mode is kept.
        var set = await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { studentIds = new[] { direct.Id }, groupIds = new[] { groupId } });
        var root = (await JsonAsync(set)).RootElement;
        Assert.Equal("SpecificStudents", root.GetProperty("accessMode").GetString());
        Assert.Equal(1, root.GetProperty("eligibleStudentCount").GetInt32());

        Assert.True(await HasAccessAsync(direct, exam));
        Assert.False(await HasAccessAsync(groupMember, exam));
    }

    [Fact]
    public async Task SpecificGroups_OnlyGroupMembersHaveAccess()
    {
        var (instructor, token) = await InstructorAsync();
        var (groupId, groupMember) = await GroupWithMemberAsync(instructor.Id, token);
        var (_, direct) = await GroupWithMemberAsync(instructor.Id, token); // in another group of the instructor
        var exam = await CreatePublishableExamAsync(token);
        await PublishedBeforePhase12Async(exam, ExamAccessMode.SpecificStudents, direct.Id);

        var set = await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token,
            new { accessMode = "SpecificGroups", studentIds = new[] { direct.Id }, groupIds = new[] { groupId } });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(1, (await JsonAsync(set)).RootElement.GetProperty("eligibleStudentCount").GetInt32());

        Assert.True(await HasAccessAsync(groupMember, exam));
        Assert.False(await HasAccessAsync(direct, exam));
    }

    [Fact]
    public async Task SpecificGroups_WithOnlyEmptyGroups_IsRefused()
    {
        var (instructor, token) = await InstructorAsync();
        var (groupId, member) = await GroupWithMemberAsync(instructor.Id, token);
        await RemoveFromGroupAsync(groupId, member.Id);
        var exam = await CreatePublishableExamAsync(token);
        var assigned = await _api.CreateUserAsync(RoleNames.Student);
        await PublishedBeforePhase12Async(exam, ExamAccessMode.SpecificStudents, assigned.Id);

        using (var problem = await AssertProblemAsync(
            await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "SpecificGroups", groupIds = new[] { groupId } }),
            HttpStatusCode.Conflict, ErrorCodes.ExamAudienceRequired))
            Assert.Contains("at least one active student", problem.RootElement.GetProperty("detail").GetString());
        Assert.True(await HasAccessAsync(assigned, exam));
    }

    [Fact]
    public async Task AllActiveStudents_EveryActiveStudentHasAccess_DeactivatedDoNot()
    {
        var (_, token) = await InstructorAsync();
        var anyStudent = await _api.CreateUserAsync(RoleNames.Student);
        var deactivated = await _api.CreateUserAsync(RoleNames.Student);
        var exam = await CreatePublishableExamAsync(token);
        await PublishedBeforePhase12Async(exam, ExamAccessMode.AllActiveStudents);

        var before = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement;
        Assert.True(before.GetProperty("openToAllStudents").GetBoolean());
        Assert.Equal("AllActiveStudents", before.GetProperty("accessMode").GetString());
        Assert.True(await HasAccessAsync(anyStudent, exam));

        var deactivatedToken = (await _api.LoginAsync(deactivated)).AccessToken;
        var countBefore = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement.GetProperty("eligibleStudentCount").GetInt32();
        await _api.UpdateUserAsync(deactivated.Id, u => u.AccountStatus = AccountStatus.Deactivated);
        var countAfter = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement.GetProperty("eligibleStudentCount").GetInt32();
        Assert.Equal(countBefore - 1, countAfter);
        Assert.NotEqual(HttpStatusCode.OK, (await _api.GetAsync($"/api/student/exams/{exam}", deactivatedToken)).StatusCode);
    }

    [Fact]
    public async Task PublishedExam_CannotLoseItsWholeAudience()
    {
        var (instructor, token) = await InstructorAsync();
        var (groupId, _) = await GroupWithMemberAsync(instructor.Id, token);
        var student = await StudentInScopeAsync(groupId, token);
        var exam = await CreatePublishableExamAsync(token);
        await PublishedBeforePhase12Async(exam, ExamAccessMode.SpecificStudents, student.Id);

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { studentIds = Array.Empty<Guid>() }),
            HttpStatusCode.Conflict, ErrorCodes.ExamAudienceRequired)) { }

        // Nothing changed.
        var after = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement;
        Assert.Equal("SpecificStudents", after.GetProperty("accessMode").GetString());
        Assert.Equal([student.Id], after.GetProperty("students").EnumerateArray().Select(s => s.GetProperty("id").GetGuid()));

        // Switching to a mode that still has students is allowed.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "SpecificGroups", groupIds = new[] { groupId } })).StatusCode);
    }

    [Fact]
    public async Task InvalidMode_AndSubjectWideAssignment_AreRejected()
    {
        var (_, token) = await InstructorAsync();
        var exam = await CreatePublishableExamAsync(token);

        using (var problem = await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "SubjectStudents" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("accessMode", out _));

        using (var problem = await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token, new { assignSubjectStudents = true }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("assignSubjectStudents", out _));
    }

    // ---- helpers ----

    private async Task<Guid> CreatePublishableExamAsync(string token)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/exams", token,
            new { title = "Access test", startsAt = DateTimeOffset.UtcNow.AddDays(2), durationMinutes = 60 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var exam = (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
        var question = await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/questions", token, new
        {
            type = "Mcq", text = "Pick one", marks = 1,
            options = new[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = false } },
        });
        Assert.True(question.IsSuccessStatusCode, await question.Content.ReadAsStringAsync(Ct));
        return exam;
    }

    // The exam as an exam published before Phase 12 with an instructor-chosen mode, optionally with students assigned
    // directly (rows written as the AddExamAccessMode migration left them).
    private async Task PublishedBeforePhase12Async(Guid examId, ExamAccessMode mode, params Guid[] students)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var exam = await db.Exams.SingleAsync(e => e.Id == examId, Ct);
        exam.Status = ExamStatus.Published;
        exam.PublishedAt = DateTimeOffset.UtcNow;
        exam.AccessMode = mode;
        db.ExamStudentAssignments.AddRange(students.Select(s => new ExamStudentAssignment { ExamId = examId, StudentId = s, AssignedAt = DateTimeOffset.UtcNow }));
        await db.SaveChangesAsync(Ct);
    }

    // A group of the instructor with one student.
    private async Task<(Guid GroupId, ApplicationUser Member)> GroupWithMemberAsync(Guid instructorId, string instructorToken)
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var group = await SendAsync(HttpMethod.Post, "/api/admin/groups", admin, new { name = $"Access {Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Created, group.StatusCode);
        var groupId = (await JsonAsync(group)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/instructors", admin, new { userIds = new[] { instructorId } })).StatusCode);
        var member = await _api.CreateUserAsync(RoleNames.Student);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/students", admin, new { userIds = new[] { member.Id } })).StatusCode);
        return (groupId, member);
    }

    // A student in the instructor's scope (added to the group, which puts them in scope).
    private async Task<ApplicationUser> StudentInScopeAsync(Guid groupId, string instructorToken)
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/students", admin, new { userIds = new[] { student.Id } })).StatusCode);
        return student;
    }

    private async Task RemoveFromGroupAsync(Guid groupId, Guid studentId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.GroupStudents.Where(g => g.GroupId == groupId && g.StudentId == studentId).ExecuteDeleteAsync(Ct);
    }

    // Whether the student sees the exam: in the exam details and in the "all" list (both use the same access rule).
    private async Task<bool> HasAccessAsync(ApplicationUser student, Guid exam)
    {
        var token = (await _api.LoginAsync(student)).AccessToken;
        var details = await _api.GetAsync($"/api/student/exams/{exam}", token);
        var list = (await JsonAsync(await _api.GetAsync("/api/student/exams?pageSize=100", token))).RootElement;
        var listed = list.GetProperty("items").EnumerateArray().Any(e => e.GetProperty("id").GetGuid() == exam);
        if (details.StatusCode == HttpStatusCode.OK)
            return true;
        Assert.Equal(HttpStatusCode.NotFound, details.StatusCode);
        Assert.False(listed);
        return false;
    }

    private async Task<string> StatusAsync(Guid examId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.Exams.AsNoTracking().SingleAsync(e => e.Id == examId, Ct)).Status.ToString();
    }

    private async Task SetAsync(Guid examId, Action<Exam> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var exam = await db.Exams.SingleAsync(e => e.Id == examId, Ct);
        change(exam);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<(ApplicationUser User, string Token)> InstructorAsync()
    {
        var user = await _api.CreateUserAsync(RoleNames.Instructor);
        return (user, (await _api.LoginAsync(user)).AccessToken);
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
