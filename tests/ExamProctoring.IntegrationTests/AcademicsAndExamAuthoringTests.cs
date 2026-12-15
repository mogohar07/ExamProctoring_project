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

// Subjects and groups (Admin), the instructor's scope, exam settings and assignments, code questions with hidden tests,
// question reorder and the computed Finished status.
[Collection(ApiCollection.Name)]
public sealed class AcademicsAndExamAuthoringTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Subjects_CreateDuplicateMembersAndScopedReads()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var name = $"Databases {Guid.NewGuid():N}"[..30];
        var code = $"DB{Random.Shared.Next(100000, 999999)}";

        var created = await SendAsync(HttpMethod.Post, "/api/admin/subjects", admin, new { name, code, description = "Relational design" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var subjectId = (await JsonAsync(created)).RootElement.GetProperty("id").GetGuid();

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, "/api/admin/subjects", admin, new { name = name.ToUpperInvariant(), code = "OTHER1" }),
            HttpStatusCode.Conflict, ErrorCodes.DuplicateSubject)) { }

        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var outsider = await _api.CreateUserAsync(RoleNames.Student);
        var added = await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{subjectId}/instructors", admin, new { userIds = new[] { instructor.Id, instructor.Id } });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal(1, (await JsonAsync(added)).RootElement.GetProperty("added").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{subjectId}/students", admin, new { userIds = new[] { student.Id } })).StatusCode);

        // A student id given as an instructor is refused on the field.
        using (var wrongRole = await AssertProblemAsync(
            await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{subjectId}/instructors", admin, new { userIds = new[] { student.Id } }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(wrongRole.RootElement.GetProperty("errors").TryGetProperty("userIds", out _));

        var instructorToken = (await _api.LoginAsync(instructor)).AccessToken;
        var mine = await JsonAsync(await _api.GetAsync("/api/subjects", instructorToken));
        Assert.Contains(mine.RootElement.GetProperty("items").EnumerateArray(), s => s.GetProperty("id").GetGuid() == subjectId);
        var studentsInScope = await JsonAsync(await _api.GetAsync("/api/instructor/students?pageSize=100", instructorToken));
        var ids = studentsInScope.RootElement.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(student.Id, ids);
        Assert.DoesNotContain(outsider.Id, ids);

        Assert.Equal(HttpStatusCode.Forbidden, (await _api.GetAsync("/api/admin/subjects", instructorToken)).StatusCode);
    }

    [Fact]
    public async Task Subject_UsedByAnExam_CannotBeDeleted()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (instructor, token) = await InstructorAsync();
        var subjectId = await SubjectWithAsync(admin, instructor.Id);
        var exam = await CreateExamAsync(token);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token,
            new { subjectId, instructions = "No notes.", passMarkPercent = 50, allowBackNavigation = false })).StatusCode);

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Delete, $"/api/admin/subjects/{subjectId}", admin), HttpStatusCode.Conflict, ErrorCodes.SubjectInUse)) { }
    }

    [Fact]
    public async Task ExamSettings_AreStored_AndASubjectTheInstructorDoesNotTeach_IsRefused()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (instructor, token) = await InstructorAsync();
        var foreignSubject = await SubjectWithAsync(admin, (await _api.CreateUserAsync(RoleNames.Instructor)).Id);
        var exam = await CreateExamAsync(token);

        var updated = await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token,
            new { plannedTotalMarks = 40, instructions = "Answer all.", passMarkPercent = 60, randomizeQuestions = true, randomizeOptions = true, allowBackNavigation = false, creationMethod = "manual" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var root = (await JsonAsync(updated)).RootElement;
        Assert.Equal(40, root.GetProperty("plannedTotalMarks").GetDecimal());
        Assert.True(root.GetProperty("randomizeQuestions").GetBoolean());
        Assert.False(root.GetProperty("allowBackNavigation").GetBoolean());

        using var problem = await AssertProblemAsync(
            await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/settings", token, new { subjectId = foreignSubject }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("subjectId", out _));
    }

    [Fact]
    public async Task Assignments_AcceptOnlyStudentsAndGroupsInTheInstructorsScope()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var (instructor, token) = await InstructorAsync();
        var subjectId = await SubjectWithAsync(admin, instructor.Id);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var outsider = await _api.CreateUserAsync(RoleNames.Student);
        await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{subjectId}/students", admin, new { userIds = new[] { student.Id } });
        var group = await SendAsync(HttpMethod.Post, "/api/admin/groups", admin, new { name = $"Section {Guid.NewGuid():N}"[..20], subjectId });
        var groupId = (await JsonAsync(group)).RootElement.GetProperty("id").GetGuid();
        await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/instructors", admin, new { userIds = new[] { instructor.Id } });
        var groupStudent = await _api.CreateUserAsync(RoleNames.Student);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/students", admin, new { userIds = new[] { groupStudent.Id } })).StatusCode);
        var exam = await CreateExamAsync(token);

        // Phase 12 (TL-E, U-4): a new exam goes to the students enrolled in its course; nobody picks students or groups.
        var emptyResponse = await _api.GetAsync($"/api/exams/{exam}/assignments", token);
        Assert.True(emptyResponse.StatusCode == HttpStatusCode.OK, await emptyResponse.Content.ReadAsStringAsync(Ct));
        var empty = (await JsonAsync(emptyResponse)).RootElement;
        Assert.False(empty.GetProperty("openToAllStudents").GetBoolean());
        Assert.Equal("CourseEnrollment", empty.GetProperty("accessMode").GetString());
        using (await AssertProblemAsync(
            await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { studentIds = new[] { student.Id }, groupIds = new[] { groupId } }),
            HttpStatusCode.Conflict, ErrorCodes.ExamAudienceByCourse)) { }

        // An exam published before Phase 12 keeps its chosen audience, which can still be changed within the instructor's
        // scope until the exam ends.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Exams.Where(e => e.Id == exam).ExecuteUpdateAsync(x => x
                .SetProperty(e => e.Status, ExamStatus.Published)
                .SetProperty(e => e.PublishedAt, DateTimeOffset.UtcNow)
                .SetProperty(e => e.AccessMode, ExamAccessMode.SpecificStudents), Ct);
        }

        var set = await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { studentIds = new[] { student.Id }, groupIds = new[] { groupId } });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var root = (await JsonAsync(set)).RootElement;
        Assert.Equal(1, root.GetProperty("eligibleStudentCount").GetInt32());
        set = await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "SpecificGroups", studentIds = new[] { student.Id }, groupIds = new[] { groupId } });
        root = (await JsonAsync(set)).RootElement;
        Assert.Equal(1, root.GetProperty("eligibleStudentCount").GetInt32());
        Assert.False(root.GetProperty("openToAllStudents").GetBoolean());
        using (await AssertProblemAsync(
            await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { accessMode = "CourseEnrollment", groupIds = new[] { groupId } }),
            HttpStatusCode.Conflict, ErrorCodes.ExamAudienceByCourse)) { }

        using (var problem = await AssertProblemAsync(
            await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/assignments", token, new { studentIds = new[] { outsider.Id } }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("studentIds", out _));

        // Another instructor sees the exam as unknown.
        var (_, otherToken) = await InstructorAsync();
        using (await AssertProblemAsync(await _api.GetAsync($"/api/exams/{exam}/assignments", otherToken), HttpStatusCode.NotFound, ErrorCodes.ExamNotFound)) { }
    }

    [Fact]
    public async Task CodeQuestion_IsStoredWithItsTests_AndReturnedToItsInstructor()
    {
        var (_, token) = await InstructorAsync();
        var exam = await CreateExamAsync(token);

        var response = await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/questions", token, new
        {
            type = "Code",
            text = "Read two integers and print their sum.",
            marks = 5,
            languages = new[] { "python", "cpp", "java" },
            defaultLanguage = "python",
            autoCompletionEnabled = false,
            starterCode = "a, b = map(int, input().split())\n",
            timeLimitSeconds = 3,
            testCases = new[] { new { input = "1 2", expectedOutput = "3", isHidden = false, weight = 1 }, new { input = "5 7", expectedOutput = "12", isHidden = true, weight = 2 } },
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var root = (await JsonAsync(response)).RootElement;
        Assert.Equal("Code", root.GetProperty("type").GetString());
        Assert.Equal(["python", "cpp", "java"], root.GetProperty("languages").EnumerateArray().Select(l => l.GetString()));
        Assert.False(root.GetProperty("autoCompletionEnabled").GetBoolean());
        Assert.Equal(3, root.GetProperty("timeLimitSeconds").GetInt32());
        var tests = root.GetProperty("testCases").EnumerateArray().ToList();
        Assert.Equal(2, tests.Count);
        Assert.True(tests[1].GetProperty("isHidden").GetBoolean());

        await using var scope = factory.Services.CreateAsyncScope();
        var questionId = root.GetProperty("id").GetGuid();
        Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<AppDbContext>().CodeTestCases.CountAsync(t => t.QuestionId == questionId, Ct));

        // A multiple-answer MCQ is reported as such.
        var mcq = await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/questions", token, new
        {
            type = "Mcq", text = "Which are prime?", marks = 2,
            options = new[] { new { text = "2", isCorrect = true }, new { text = "4", isCorrect = false }, new { text = "5", isCorrect = true } },
        });
        Assert.Equal(HttpStatusCode.Created, mcq.StatusCode);
        Assert.True((await JsonAsync(mcq)).RootElement.GetProperty("allowsMultipleAnswers").GetBoolean());
    }

    [Fact]
    public async Task Reorder_SetsTheNewPositions_AndNeedsEveryQuestionOnce()
    {
        var (_, token) = await InstructorAsync();
        var exam = await CreateExamAsync(token);
        var ids = new List<Guid>();
        for (var i = 1; i <= 3; i++)
        {
            var created = await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/questions", token, new { type = "Essay", text = $"Question {i}", marks = 1 });
            ids.Add((await JsonAsync(created)).RootElement.GetProperty("id").GetGuid());
        }

        var reordered = await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/questions/order", token, new { questionIds = new[] { ids[2], ids[0], ids[1] } });

        Assert.Equal(HttpStatusCode.OK, reordered.StatusCode);
        var items = (await JsonAsync(reordered)).RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([ids[2], ids[0], ids[1]], items.Select(q => q.GetProperty("id").GetGuid()));
        Assert.Equal([1, 2, 3], items.Select(q => q.GetProperty("position").GetInt32()));

        using var problem = await AssertProblemAsync(
            await SendAsync(HttpMethod.Put, $"/api/exams/{exam}/questions/order", token, new { questionIds = new[] { ids[0], ids[0], ids[1] } }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task PublishedExam_AfterItsEnd_IsListedAndShownAsFinished()
    {
        var (instructor, token) = await InstructorAsync();
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddHours(-3);
        var ended = new Exam { Id = Guid.NewGuid(), InstructorId = instructor.Id, Title = "Ended", StartsAt = start, DurationMinutes = 60, WarningLimit = 20, Status = ExamStatus.Published, PublishedAt = start.AddDays(-1) };
        var running = new Exam { Id = Guid.NewGuid(), InstructorId = instructor.Id, Title = "Running", StartsAt = start.AddHours(2.5), DurationMinutes = 60, WarningLimit = 20, Status = ExamStatus.Published, PublishedAt = start.AddDays(-1) };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Exams.AddRange(ended, running);
            await db.SaveChangesAsync(Ct);
        }

        var finished = (await JsonAsync(await _api.GetAsync("/api/exams?status=Finished", token))).RootElement.GetProperty("items").EnumerateArray().ToList();
        var published = (await JsonAsync(await _api.GetAsync("/api/exams?status=Published", token))).RootElement.GetProperty("items").EnumerateArray().ToList();

        Assert.Equal([ended.Id], finished.Select(e => e.GetProperty("id").GetGuid()));
        Assert.Equal("Finished", finished[0].GetProperty("status").GetString());
        Assert.Equal([running.Id], published.Select(e => e.GetProperty("id").GetGuid()));
        Assert.Equal("Finished", (await JsonAsync(await _api.GetAsync($"/api/exams/{ended.Id}", token))).RootElement.GetProperty("status").GetString());
    }

    private async Task<Guid> SubjectWithAsync(string adminToken, Guid instructorId)
    {
        var created = await SendAsync(HttpMethod.Post, "/api/admin/subjects", adminToken, new { name = $"Subject {Guid.NewGuid():N}" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await JsonAsync(created)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/admin/subjects/{id}/instructors", adminToken, new { userIds = new[] { instructorId } })).StatusCode);
        return id;
    }

    private async Task<Guid> CreateExamAsync(string token)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/exams", token,
            new { title = "Authoring test", startsAt = DateTimeOffset.UtcNow.AddDays(2), durationMinutes = 60 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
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
