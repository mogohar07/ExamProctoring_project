using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Phase 12 (TL-E, U-4, U-7, Q14): a published exam goes to every student actively enrolled in its course. Nobody picks
// students or groups. A late enrollee gets the exam and its notification; a removed student keeps only an exam they
// already started. Exams published before Phase 12 keep their audience (ExamAccessModeTests).
[Collection(ApiCollection.Name)]
public sealed class CourseExamDistributionTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publishing_NeedsACourseWithAnEnrolledStudent_AndGivesTheExamToTheCourseOnly()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (instructor, token) = await InstructorAsync();
        var enrolled = await _api.CreateUserAsync(RoleNames.Student);
        var outsider = await _api.CreateUserAsync(RoleNames.Student);
        var groupMember = await _api.CreateUserAsync(RoleNames.Student);
        var exam = await CreatePublishableExamAsync(token);

        var details = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}", token))).RootElement;
        Assert.Equal("CourseEnrollment", details.GetProperty("accessMode").GetString());

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/publish", token), HttpStatusCode.Conflict, ErrorCodes.ExamCourseRequired)) { }

        var course = await CourseSeeding.SeedCourseAsync(factory, instructor.Id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token, new { subjectId = course })).StatusCode);
        using (var problem = await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/publish", token), HttpStatusCode.Conflict, ErrorCodes.ExamAudienceRequired))
            Assert.Contains("enrolled in this exam's course", problem.RootElement.GetProperty("detail").GetString());

        // Groups give no access to the exam (U-7): a group of the course with a member who is not enrolled.
        var group = await SendAsync(HttpMethod.Post, "/api/admin/groups", admin, new { name = $"Sec {Guid.NewGuid():N}"[..20], subjectId = course });
        var groupId = (await JsonAsync(group)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/students", admin, new { userIds = new[] { groupMember.Id } })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{course}/students", admin, new { userIds = new[] { enrolled.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/publish", token)).StatusCode);

        var assignments = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement;
        Assert.Equal("CourseEnrollment", assignments.GetProperty("accessMode").GetString());
        Assert.Equal(1, assignments.GetProperty("eligibleStudentCount").GetInt32());
        Assert.True(await HasAccessAsync(enrolled, exam));
        Assert.False(await HasAccessAsync(outsider, exam));
        Assert.False(await HasAccessAsync(groupMember, exam));
        Assert.Equal(1, await PublishedNotificationsAsync(enrolled.Id, exam));
        Assert.Equal(0, await PublishedNotificationsAsync(outsider.Id, exam));

        // Nobody picks students for it, before or after publishing.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "AllActiveStudents" }),
            HttpStatusCode.Conflict, ErrorCodes.ExamAudienceByCourse)) { }
        Assert.False(await HasAccessAsync(outsider, exam));
    }

    [Fact]
    public async Task ALateEnrollee_GetsTheExamAndOneNotification_AndADeactivatedStudentDoesNot()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (instructor, token) = await InstructorAsync();
        var first = await _api.CreateUserAsync(RoleNames.Student);
        var late = await _api.CreateUserAsync(RoleNames.Student);
        var course = await CourseSeeding.SeedCourseAsync(factory, instructor.Id, first.Id);
        var exam = await CreatePublishableExamAsync(token, course);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/publish", token)).StatusCode);
        Assert.False(await HasAccessAsync(late, exam));

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{course}/students", admin, new { userIds = new[] { late.Id } })).StatusCode);
        Assert.True(await HasAccessAsync(late, exam));
        Assert.Equal(1, await PublishedNotificationsAsync(late.Id, exam));
        Assert.Equal(1, await PublishedNotificationsAsync(first.Id, exam));

        // Removed and enrolled again: the exam comes back without a second notification.
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{course}/students/{late.Id}", admin)).StatusCode);
        Assert.False(await HasAccessAsync(late, exam));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{course}/students", admin, new { userIds = new[] { late.Id } })).StatusCode);
        Assert.True(await HasAccessAsync(late, exam));
        Assert.Equal(1, await PublishedNotificationsAsync(late.Id, exam));

        // A deactivated account is not in the audience, even while enrolled.
        var lateToken = (await _api.LoginAsync(late)).AccessToken;
        await _api.UpdateUserAsync(late.Id, u => u.AccountStatus = AccountStatus.Deactivated);
        Assert.NotEqual(HttpStatusCode.OK, (await _api.GetAsync($"/api/student/exams/{exam}", lateToken)).StatusCode);
        var assignments = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement;
        Assert.Equal(1, assignments.GetProperty("eligibleStudentCount").GetInt32());
    }

    [Fact]
    public async Task ARemovedStudent_KeepsOnlyAnExamTheyAlreadyStarted()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (instructor, token) = await InstructorAsync();
        var started = await _api.CreateUserAsync(RoleNames.Student);
        var notStarted = await _api.CreateUserAsync(RoleNames.Student);
        var stays = await _api.CreateUserAsync(RoleNames.Student);
        var course = await CourseSeeding.SeedCourseAsync(factory, instructor.Id, started.Id, notStarted.Id, stays.Id);
        var exam = await CreatePublishableExamAsync(token, course);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/publish", token)).StatusCode);
        var attempt = await StartAttemptAsync(exam, started.Id);

        foreach (var removed in new[] { started.Id, notStarted.Id })
            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{course}/students/{removed}", admin)).StatusCode);

        Assert.True(await HasAccessAsync(started, exam));
        Assert.False(await HasAccessAsync(notStarted, exam));
        Assert.True(await HasAccessAsync(stays, exam));
        var startedToken = (await _api.LoginAsync(started)).AccessToken;
        var details = (await JsonAsync(await _api.GetAsync($"/api/student/exams/{exam}", startedToken))).RootElement;
        Assert.Equal(attempt, details.GetProperty("attempt").GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task ThePublishedExamsCourse_IsFixed_UntilItIsUnpublished()
    {
        var (instructor, token) = await InstructorAsync();
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var course = await CourseSeeding.SeedCourseAsync(factory, instructor.Id, student.Id);
        var other = await CourseSeeding.SeedCourseAsync(factory, instructor.Id, student.Id);
        var exam = await CreatePublishableExamAsync(token, course);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/publish", token)).StatusCode);

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token, new { subjectId = other }),
            HttpStatusCode.Conflict, ErrorCodes.ExamNotEditable)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token, new { subjectId = (Guid?)null }),
            HttpStatusCode.Conflict, ErrorCodes.ExamNotEditable)) { }
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token, new { subjectId = course, passMarkPercent = 50 })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/unpublish", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token, new { subjectId = other })).StatusCode);
    }

    [Fact]
    public async Task AnExamPublishedBeforePhase12_UsesTheCourseOnceItIsPublishedAgain()
    {
        var (instructor, token) = await InstructorAsync();
        var enrolled = await _api.CreateUserAsync(RoleNames.Student);
        var assignedOnly = await _api.CreateUserAsync(RoleNames.Student);
        var course = await CourseSeeding.SeedCourseAsync(factory, instructor.Id, enrolled.Id);
        var exam = await CreatePublishableExamAsync(token, course);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Exams.Where(e => e.Id == exam).ExecuteUpdateAsync(x => x
                .SetProperty(e => e.Status, ExamStatus.Published)
                .SetProperty(e => e.PublishedAt, DateTimeOffset.UtcNow)
                .SetProperty(e => e.AccessMode, ExamAccessMode.SpecificStudents), Ct);
            db.ExamStudentAssignments.Add(new ExamStudentAssignment { ExamId = exam, StudentId = assignedOnly.Id, AssignedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        // Kept as it was published.
        Assert.True(await HasAccessAsync(assignedOnly, exam));
        Assert.False(await HasAccessAsync(enrolled, exam));

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/unpublish", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/publish", token)).StatusCode);

        var assignments = (await JsonAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", token))).RootElement;
        Assert.Equal("CourseEnrollment", assignments.GetProperty("accessMode").GetString());
        Assert.True(await HasAccessAsync(enrolled, exam));
        Assert.False(await HasAccessAsync(assignedOnly, exam));
    }

    // ---- helpers ----

    // A Draft exam with one MCQ, optionally in a course.
    private async Task<Guid> CreatePublishableExamAsync(string token, Guid? course = null)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/exams", token,
            new { title = "Course exam", startsAt = DateTimeOffset.UtcNow.AddDays(2), durationMinutes = 60, settings = course is null ? null : new { subjectId = course } });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var exam = (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
        var question = await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/questions", token, new
        {
            type = "Mcq", text = "Pick one", marks = 1,
            options = new[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = false } },
        });
        Assert.True(question.IsSuccessStatusCode, await question.Content.ReadAsStringAsync(Ct));
        return exam;
    }

    // An attempt in progress, written directly (the start endpoint needs the exam to be open).
    private async Task<Guid> StartAttemptAsync(Guid examId, Guid studentId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var question = await db.Questions.Where(q => q.ExamId == examId).Select(q => q.Id).FirstAsync(Ct);
        var attempt = new ExamAttempt
        {
            Id = Guid.NewGuid(), ExamId = examId, StudentId = studentId, StartedAt = DateTimeOffset.UtcNow,
            Deadline = DateTimeOffset.UtcNow.AddHours(1), QuestionOrder = question.ToString(),
        };
        db.ExamAttempts.Add(attempt);
        await db.SaveChangesAsync(Ct);
        return attempt.Id;
    }

    private async Task<int> PublishedNotificationsAsync(Guid userId, Guid examId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Notifications.CountAsync(n => n.UserId == userId && n.ExamId == examId && n.Type == NotificationTypes.ExamPublished, Ct);
    }

    // Whether the student sees the exam: in the exam details and in the "all" list (both use the same access rule).
    private async Task<bool> HasAccessAsync(ApplicationUser student, Guid exam)
    {
        var token = (await _api.LoginAsync(student)).AccessToken;
        var details = await _api.GetAsync($"/api/student/exams/{exam}", token);
        var list = (await JsonAsync(await _api.GetAsync("/api/student/exams?pageSize=100", token))).RootElement;
        var listed = list.GetProperty("items").EnumerateArray().Any(e => e.GetProperty("id").GetGuid() == exam);
        Assert.Equal(details.StatusCode == HttpStatusCode.OK, listed);
        if (details.StatusCode != HttpStatusCode.OK)
            Assert.Equal(HttpStatusCode.NotFound, details.StatusCode);
        return listed;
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
