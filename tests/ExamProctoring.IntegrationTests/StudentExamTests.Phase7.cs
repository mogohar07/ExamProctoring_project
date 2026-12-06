using ExamProctoring.IntegrationTests.TestSupport;
using System.Net;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Phase 7: in-app notifications and the role dashboards.
public sealed partial class StudentExamTests
{
    [Fact]
    public async Task PublishingAndCancelling_NotifyTheAssignedStudents_AndTheInboxWorks()
    {
        var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var outsider = await _api.CreateUserAsync(RoleNames.Student);
        var examId = await SeedFutureDraftAsync(instructorUser.Id, student.Id);
        var instructor = (await _api.LoginAsync(instructorUser)).AccessToken;
        var token = (await _api.LoginAsync(student)).AccessToken;
        var other = (await _api.LoginAsync(outsider)).AccessToken;

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{examId}/publish", instructor)).StatusCode);

        var inbox = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications", token))).RootElement;
        var published = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal(NotificationTypes.ExamPublished, published.GetProperty("type").GetString());
        Assert.Equal(examId, published.GetProperty("examId").GetGuid());
        Assert.Equal(JsonValueKind.Null, published.GetProperty("readAt").ValueKind);
        Assert.Equal(1, inbox.GetProperty("unreadCount").GetInt32());
        Assert.Equal(1, (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications/unread-count", token))).RootElement.GetProperty("unreadCount").GetInt32());

        // Not enrolled: nothing. And nobody can read someone else's notification.
        var otherInbox = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications", other))).RootElement;
        Assert.DoesNotContain(otherInbox.GetProperty("items").EnumerateArray(), n => n.GetProperty("examId").ValueKind != JsonValueKind.Null && n.GetProperty("examId").GetGuid() == examId);
        var notificationId = published.GetProperty("id").GetGuid();
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/notifications/{notificationId}/read", other), HttpStatusCode.NotFound, ErrorCodes.NotificationNotFound)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, "/api/notifications/not-a-guid/read", token), HttpStatusCode.NotFound, ErrorCodes.NotificationNotFound)) { }

        var read = (await JsonAsync(await SendAsync(HttpMethod.Post, $"/api/notifications/{notificationId}/read", token))).RootElement;
        Assert.NotEqual(JsonValueKind.Null, read.GetProperty("readAt").ValueKind);
        Assert.Equal(0, (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications/unread-count", token))).RootElement.GetProperty("unreadCount").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{examId}/cancel", instructor)).StatusCode);
        var unread = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications?unreadOnly=true", token))).RootElement;
        var cancelled = Assert.Single(unread.GetProperty("items").EnumerateArray());
        Assert.Equal(NotificationTypes.ExamCancelled, cancelled.GetProperty("type").GetString());
        Assert.Equal(1, unread.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, unread.GetProperty("unreadCount").GetInt32());

        Assert.Equal(0, (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/notifications/read-all", token))).RootElement.GetProperty("unreadCount").GetInt32());
        Assert.Empty((await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications?unreadOnly=true", token))).RootElement.GetProperty("items").EnumerateArray());
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, "/api/notifications?pageSize=0", token), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        // Every role has an inbox (the instructor's is empty here).
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/notifications", instructor)).StatusCode);
    }

    [Fact]
    public async Task Termination_GradingNeeded_AndResultsReleased_AreNotified()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Exams.Where(e => e.Id == seeded.ExamId).ExecuteUpdateAsync(s => s.SetProperty(e => e.WarningLimit, 1), Ct);
        }

        var token = (await WebLoginAsync(student)).AccessToken;
        var instructor = (await _api.LoginAsync(seeded.Instructor)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement.GetProperty("id").GetGuid();
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}", token, new { text = "An answer." });
        var state = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/events", token, new { type = "TabOrWindowSwitch" }))).RootElement;
        Assert.True(state.GetProperty("terminated").GetBoolean());

        var studentInbox = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications", token))).RootElement;
        var ended = Assert.Single(studentInbox.GetProperty("items").EnumerateArray());
        Assert.Equal(NotificationTypes.AttemptTerminated, ended.GetProperty("type").GetString());
        Assert.Equal(attemptId, ended.GetProperty("attemptId").GetGuid());

        // The essay waits for the instructor (the code answer is empty, so it scores 0): one notification for the attempt.
        // Phase 13 (U-25): the instructor is also alerted once that the attempt was terminated.
        var instructorInbox = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications", instructor))).RootElement;
        var instructorItems = instructorInbox.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, instructorItems.Count);
        var toMark = Assert.Single(instructorItems, n => n.GetProperty("type").GetString() == NotificationTypes.GradingNeeded);
        Assert.Contains("1 answer", toMark.GetProperty("body").GetString());
        var alert = Assert.Single(instructorItems, n => n.GetProperty("type").GetString() == NotificationTypes.ProctoringAlert);
        Assert.Equal(attemptId, alert.GetProperty("attemptId").GetGuid());

        var dashboard = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", instructor))).RootElement;
        Assert.Equal(1, dashboard.GetProperty("answersToGrade").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("attemptsToGrade").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("pendingIncidents").GetInt32());
        Assert.Equal(2, dashboard.GetProperty("unreadNotifications").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}/marks", instructor, new { marks = 3 })).StatusCode);
        using (factory.Clock.Advance(TimeSpan.FromMinutes(61)))
        {
            var before = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", instructor))).RootElement;
            Assert.Equal(0, before.GetProperty("answersToGrade").GetInt32());
            Assert.Equal(1, before.GetProperty("examsAwaitingRelease").GetInt32());
            Assert.Equal(1, before.GetProperty("examsReadyToRelease").GetInt32());
            Assert.Equal(1, before.GetProperty("exams").GetProperty("finished").GetInt32());

            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/results/release", instructor)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/results/release", instructor)).StatusCode);

            var released = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/notifications?unreadOnly=true", token))).RootElement.GetProperty("items").EnumerateArray()
                .Where(n => n.GetProperty("type").GetString() == NotificationTypes.ResultsReleased).ToList();
            Assert.Equal(attemptId, Assert.Single(released).GetProperty("attemptId").GetGuid());

            var studentDashboard = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/dashboard", token))).RootElement;
            Assert.Equal(1, studentDashboard.GetProperty("resultsReleased").GetInt32());
            Assert.Equal(33.33m, studentDashboard.GetProperty("averagePercent").GetDecimal());
            await AssertMatchesListsAsync(studentDashboard, token);

            var after = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", instructor))).RootElement;
            Assert.Equal(0, after.GetProperty("examsAwaitingRelease").GetInt32());
        }
    }

    [Fact]
    public async Task Dashboards_CountEachRolesOwnScope_AndAreRoleRestricted()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var upcoming = await SeedFutureDraftAsync(seeded.Instructor.Id, student.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Exams.Where(e => e.Id == upcoming).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, ExamStatus.Published).SetProperty(e => e.PublishedAt, DateTimeOffset.UtcNow), Ct);
        }

        var token = (await _api.LoginAsync(student)).AccessToken;
        var instructor = (await _api.LoginAsync(seeded.Instructor)).AccessToken;
        var admin = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Admin))).AccessToken;

        // Other tests' unassigned exams are open to every student, so the student's counts are compared with their lists.
        var mine = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/dashboard", token))).RootElement;
        await AssertMatchesListsAsync(mine, token);
        Assert.True(mine.GetProperty("availableExams").GetInt32() >= 1);
        Assert.True(mine.GetProperty("upcomingExams").GetInt32() >= 1);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("averagePercent").ValueKind);
        var raw = await (await SendAsync(HttpMethod.Get, "/api/student/dashboard", token)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(ModelAnswer, raw);
        Assert.DoesNotContain("isCorrect", raw, StringComparison.OrdinalIgnoreCase);

        var teaching = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", instructor))).RootElement;
        Assert.Equal(2, teaching.GetProperty("exams").GetProperty("published").GetInt32());
        Assert.Equal(2, teaching.GetProperty("exams").GetProperty("total").GetInt32());
        Assert.Equal(1, teaching.GetProperty("examsOpenNow").GetInt32());
        Assert.Equal(2, teaching.GetProperty("nextExams").GetArrayLength());
        Assert.Equal("Open", teaching.GetProperty("nextExams")[0].GetProperty("phase").GetString());

        // A new instructor sees only their own (empty) scope.
        var stranger = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        var empty = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", stranger))).RootElement;
        Assert.Equal(0, empty.GetProperty("exams").GetProperty("total").GetInt32());
        Assert.Empty(empty.GetProperty("nextExams").EnumerateArray());

        var overview = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/admin/dashboard", admin))).RootElement;
        var roles = overview.GetProperty("users").EnumerateArray().ToDictionary(r => r.GetProperty("role").GetString()!, r => r);
        Assert.Equal(RoleNames.All.Order(), roles.Keys.Order());
        Assert.True(roles[RoleNames.Student].GetProperty("active").GetInt32() >= 1);
        Assert.True(roles[RoleNames.Instructor].GetProperty("total").GetInt32() >= 2);
        Assert.True(overview.GetProperty("exams").GetProperty("published").GetInt32() >= 2);
        Assert.True(overview.GetProperty("examsOpenNow").GetInt32() >= 1);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/admin/dashboard", instructor)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/instructor/dashboard", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/student/dashboard", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/notifications", Ct)).StatusCode);
    }

    // The dashboard's counts equal the totals of the student's exam lists, and its next exams are the first available
    // exams, then the first upcoming ones.
    private async Task AssertMatchesListsAsync(JsonElement dashboard, string token)
    {
        async Task<JsonElement> ListAsync(string filter) =>
            (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams?filter={filter}&pageSize=100", token))).RootElement;
        var available = await ListAsync("available");
        var upcoming = await ListAsync("upcoming");
        var completed = await ListAsync("completed");
        Assert.Equal(available.GetProperty("totalCount").GetInt32(), dashboard.GetProperty("availableExams").GetInt32());
        Assert.Equal(upcoming.GetProperty("totalCount").GetInt32(), dashboard.GetProperty("upcomingExams").GetInt32());
        Assert.Equal(completed.GetProperty("totalCount").GetInt32(), dashboard.GetProperty("completedExams").GetInt32());
        var expected = available.GetProperty("items").EnumerateArray().Concat(upcoming.GetProperty("items").EnumerateArray())
            .Take(5).Select(e => e.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(expected, dashboard.GetProperty("nextExams").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList());
    }

    // A Draft exam that starts tomorrow, with one valid MCQ, in a course where the student is enrolled (Phase 12: a
    // published exam goes to the students enrolled in its course).
    private async Task<Guid> SeedFutureDraftAsync(Guid instructorId, Guid studentId)
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddDays(1);
        var course = await CourseSeeding.SeedCourseAsync(factory, instructorId, studentId);
        var exam = new Exam
        {
            Id = Guid.NewGuid(), InstructorId = instructorId, Title = "Notified exam", StartsAt = start, DurationMinutes = 60,
            SubjectId = course, AccessMode = ExamAccessMode.CourseEnrollment,
        };
        var mcq = McqQuestion(exam.Id, 1, 2, correct: [true, false]);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Exams.Add(exam);
        db.Questions.Add(mcq.Question);
        db.QuestionOptions.AddRange(mcq.Options);
        await db.SaveChangesAsync(Ct);
        return exam.Id;
    }
}
