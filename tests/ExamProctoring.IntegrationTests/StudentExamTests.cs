using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Students taking an exam on the website: the website-only rule, start/resume, autosave, back navigation, the server
// deadline, submit, auto-submit and automatic grading. Nothing secret (correct options, model answers, hidden tests)
// reaches the student.
[Collection(ApiCollection.Name)]
public sealed partial class StudentExamTests(ApiFactory factory)
{
    private const string HiddenInput = "hidden-input-7f3a";
    private const string ModelAnswer = "model-answer-91c2";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AttemptEndpoints_RefuseASessionNotOpenedOnTheWebsite()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);

        // Mobile app / tool: no Origin at login, so the session is not a web session.
        var mobile = (await _api.LoginAsync(student)).AccessToken;
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/attempts", mobile, origin: ApiFactory.WebOrigin),
            HttpStatusCode.Forbidden, ErrorCodes.WebClientRequired)) { }

        // Listing and details work from any client.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/student/exams", mobile)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/student/exams/{seeded.ExamId}", mobile)).StatusCode);

        // A web session used from somewhere that is not the website.
        var web = await WebLoginAsync(student);
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/attempts", web.AccessToken),
            HttpStatusCode.Forbidden, ErrorCodes.WebClientRequired)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/attempts", web.AccessToken, origin: "https://evil.example"),
            HttpStatusCode.Forbidden, ErrorCodes.WebClientRequired)) { }

        // Same-origin browser request without an Origin header (a GET behind a reverse proxy).
        // Consent to proctoring comes first.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/attempts", web.AccessToken, origin: ApiFactory.WebOrigin),
            HttpStatusCode.Conflict, ErrorCodes.ConsentRequired)) { }
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/consent", web.AccessToken, new { accepted = false }, ApiFactory.WebOrigin),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/consent", web.AccessToken, new { accepted = true }, ApiFactory.WebOrigin)).StatusCode);
        var details = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{seeded.ExamId}", web.AccessToken))).RootElement;
        Assert.True(details.GetProperty("proctoringConsentGiven").GetBoolean());
        var started = await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/attempts", web.AccessToken, origin: ApiFactory.WebOrigin);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var attemptId = (await JsonAsync(started)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}", web.AccessToken, fetchSite: "same-origin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}", web.AccessToken, fetchSite: "cross-site")).StatusCode);

        // Refreshing keeps the session a web session, even though the refresh call itself carries no Origin.
        var refreshed = await SessionFromAsync(await _api.RefreshAsync(web.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/time", refreshed.AccessToken, origin: ApiFactory.WebOrigin)).StatusCode);
    }

    [Fact]
    public async Task StudentTakesTheExam_AnswersAreSaved_SubmitGradesMcqAndLeavesEssayPending()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var token = (await WebLoginAsync(student)).AccessToken;

        var available = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/exams?filter=available", token))).RootElement;
        var listed = available.GetProperty("items").EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == seeded.ExamId);
        Assert.True(listed.GetProperty("canStart").GetBoolean());
        Assert.Equal(3, listed.GetProperty("questionCount").GetInt32());
        Assert.Equal(9, listed.GetProperty("totalMarks").GetDecimal());

        var startResponse = await StartAsync(seeded.ExamId, token);
        Assert.Equal(HttpStatusCode.OK, startResponse.StatusCode);
        var raw = await startResponse.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("isCorrect", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ModelAnswer, raw);
        Assert.DoesNotContain(HiddenInput, raw);
        var attempt = JsonDocument.Parse(raw).RootElement;
        var attemptId = attempt.GetProperty("id").GetGuid();
        Assert.Equal("InProgress", attempt.GetProperty("status").GetString());
        Assert.Equal(3, attempt.GetProperty("questions").GetArrayLength());
        Assert.True(attempt.GetProperty("remainingSeconds").GetInt32() > 0);
        var code = attempt.GetProperty("questions").EnumerateArray().Single(q => q.GetProperty("type").GetString() == "Code");
        Assert.Single(code.GetProperty("exampleTests").EnumerateArray());

        // Starting again resumes the same attempt.
        var resumed = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement;
        Assert.Equal(attemptId, resumed.GetProperty("id").GetGuid());

        // Autosave, then an older autosave arriving late is ignored.
        var saved = await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.McqId}", token, new { selectedOptionIds = new[] { seeded.CorrectOptionId }, revision = 2 });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var stale = (await JsonAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.McqId}", token, new { selectedOptionIds = new[] { seeded.WrongOptionId }, revision = 1 }))).RootElement;
        Assert.True(stale.GetProperty("stale").GetBoolean());
        Assert.Equal(2, stale.GetProperty("revision").GetInt32());

        // Two options on a single-answer question, and an option of another question, are refused.
        using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.McqId}", token,
            new { selectedOptionIds = new[] { seeded.CorrectOptionId, seeded.WrongOptionId } }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.McqId}", token,
            new { selectedOptionIds = new[] { Guid.NewGuid() } }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}", token, new { text = "Normalization removes redundancy." })).StatusCode);

        var reread = (await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token))).RootElement;
        var mcq = reread.GetProperty("questions").EnumerateArray().Single(q => q.GetProperty("id").GetGuid() == seeded.McqId);
        Assert.Equal([seeded.CorrectOptionId], mcq.GetProperty("answer").GetProperty("selectedOptionIds").EnumerateArray().Select(o => o.GetGuid()));

        var submitted = (await JsonAsync(await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token))).RootElement;
        Assert.Equal("Submitted", submitted.GetProperty("status").GetString());
        // Submitting again is harmless; answering after submitting is refused.
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token)).StatusCode);
        using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}", token, new { text = "late" }),
            HttpStatusCode.Conflict, ErrorCodes.AttemptClosed)) { }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct);
        var answers = await db.AttemptAnswers.AsNoTracking().Where(a => a.AttemptId == attemptId).ToDictionaryAsync(a => a.QuestionId, Ct);
        Assert.Equal(GradingStatus.Pending, row.GradingStatus);
        Assert.Null(row.TotalScore);
        Assert.Equal(2, answers[seeded.McqId].AwardedMarks);
        Assert.Null(answers[seeded.EssayId].AwardedMarks);
        // The unanswered code question is recorded with 0.
        Assert.Equal(0, answers[seeded.CodeId].AwardedMarks);
        Assert.Equal("web", row.ClientKind);
    }

    [Fact]
    public async Task MultipleAnswerMcq_IsAllOrNothing_AndAnAllMcqAttemptIsFullyGraded()
    {
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructor.Id);
        var exact = McqQuestion(exam.Id, 1, 4, correct: [true, true, false]);
        var partial = McqQuestion(exam.Id, 2, 3, correct: [true, true, false]);
        await SaveAsync(exam, student.Id, [exact, partial]);
        var token = (await WebLoginAsync(student)).AccessToken;

        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();
        var view = (await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token))).RootElement;
        Assert.All(view.GetProperty("questions").EnumerateArray(), q => Assert.True(q.GetProperty("allowsMultipleAnswers").GetBoolean()));

        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{exact.Question.Id}", token, new { selectedOptionIds = new[] { exact.Options[0].Id, exact.Options[1].Id } });
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{partial.Question.Id}", token, new { selectedOptionIds = new[] { partial.Options[0].Id } });
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token);

        await using var scope = factory.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct);
        Assert.Equal(GradingStatus.Graded, row.GradingStatus);
        Assert.Equal(4, row.TotalScore);
    }

    [Fact]
    public async Task WithoutBackNavigation_EarlierQuestionsCannotBeChanged()
    {
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructor.Id);
        exam.AllowBackNavigation = false;
        var first = McqQuestion(exam.Id, 1, 1, correct: [true, false]);
        var second = McqQuestion(exam.Id, 2, 1, correct: [true, false]);
        await SaveAsync(exam, student.Id, [first, second]);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(exam.Id, token))).RootElement.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{second.Question.Id}", token, new { selectedOptionIds = new[] { second.Options[0].Id } })).StatusCode);
        using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{first.Question.Id}", token, new { selectedOptionIds = new[] { first.Options[0].Id } }),
            HttpStatusCode.Conflict, ErrorCodes.BackNavigationDisabled)) { }

        var view = (await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token))).RootElement;
        Assert.True(view.GetProperty("questions")[0].GetProperty("locked").GetBoolean());
        Assert.False(view.GetProperty("questions")[1].GetProperty("locked").GetBoolean());
        Assert.Equal(2, view.GetProperty("currentPosition").GetInt32());

        // Progress: going back is refused, staying is fine, and out-of-range positions are invalid.
        using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/progress", token, new { position = 1 }),
            HttpStatusCode.Conflict, ErrorCodes.BackNavigationDisabled)) { }
        Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/progress", token, new { position = 2 })).StatusCode);
        using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/progress", token, new { position = 3 }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
    }

    [Fact]
    public async Task AfterTheDeadline_TheAttemptIsAutoSubmitted_AndAnswersAreRefused()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var token = (await WebLoginAsync(student)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement.GetProperty("id").GetGuid();
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.McqId}", token, new { selectedOptionIds = new[] { seeded.WrongOptionId } });

        using (factory.Clock.Advance(TimeSpan.FromMinutes(61)))
        {
            using (await AssertProblemAsync(await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.McqId}", token, new { selectedOptionIds = new[] { seeded.CorrectOptionId } }),
                HttpStatusCode.Conflict, ErrorCodes.AttemptClosed)) { }
            var time = (await JsonAsync(await Web(HttpMethod.Get, $"/api/attempts/{attemptId}/time", token))).RootElement;
            Assert.Equal("AutoSubmitted", time.GetProperty("status").GetString());
            Assert.Equal(0, time.GetProperty("remainingSeconds").GetInt32());
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, Ct);
        Assert.Equal(row.Deadline, row.SubmittedAt);
        Assert.Equal(0, (await db.AttemptAnswers.AsNoTracking().SingleAsync(a => a.AttemptId == attemptId && a.QuestionId == seeded.McqId, Ct)).AwardedMarks);
    }

    [Fact]
    public async Task UnassignedOrNotYetOpenExams_CannotBeStarted()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var other = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(other.Id);
        var token = (await WebLoginAsync(student)).AccessToken;
        using (await AssertProblemAsync(await StartAsync(seeded.ExamId, token), HttpStatusCode.NotFound, ErrorCodes.ExamNotFound)) { }
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/student/exams/{seeded.ExamId}", token)).StatusCode);

        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var upcoming = NewOpenExam(instructor.Id);
        upcoming.StartsAt = DateTimeOffset.UtcNow.AddHours(2);
        await SaveAsync(upcoming, student.Id, [McqQuestion(upcoming.Id, 1, 1, correct: [true, false])]);
        using (await AssertProblemAsync(await StartAsync(upcoming.Id, token), HttpStatusCode.Conflict, ErrorCodes.ExamNotAvailable)) { }
        var listed = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/student/exams?filter=upcoming", token))).RootElement;
        Assert.Contains(listed.GetProperty("items").EnumerateArray(), e => e.GetProperty("id").GetGuid() == upcoming.Id);

        // Instructors cannot use the student endpoints.
        var instructorToken = (await _api.LoginAsync(instructor)).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/student/exams", instructorToken)).StatusCode);
    }

    [Fact]
    public async Task Instructor_ReviewsAndMarks_ReleasesResults_AndTheStudentSeesThem()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var token = (await WebLoginAsync(student)).AccessToken;
        var instructor = (await _api.LoginAsync(seeded.Instructor)).AccessToken;
        var attemptId = (await JsonAsync(await StartAsync(seeded.ExamId, token))).RootElement.GetProperty("id").GetGuid();
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.McqId}", token, new { selectedOptionIds = new[] { seeded.CorrectOptionId } });
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}", token, new { text = "=cmd|' /C calc'!A0 is not a formula here" });
        await Web(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}", token, new { code = "print(sum(map(int, input().split())))", language = "python" });

        // Marking an open attempt is refused.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}/marks", instructor, new { marks = 1 }),
            HttpStatusCode.Conflict, ErrorCodes.AttemptNotSubmitted)) { }
        await Web(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", token);

        var list = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/exams/{seeded.ExamId}/attempts", instructor))).RootElement;
        var row = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(student.Id, row.GetProperty("studentId").GetGuid());
        Assert.Equal(2, row.GetProperty("answersToGrade").GetInt32());
        Assert.Equal(9, row.GetProperty("maxScore").GetDecimal());

        var reviewRaw = await (await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/review", instructor)).Content.ReadAsStringAsync(Ct);
        Assert.Contains(HiddenInput, reviewRaw);
        Assert.Contains(ModelAnswer, reviewRaw);
        var review = JsonDocument.Parse(reviewRaw).RootElement;
        var mcq = review.GetProperty("answers").EnumerateArray().Single(a => a.GetProperty("questionId").GetGuid() == seeded.McqId);
        Assert.Equal(2, mcq.GetProperty("awardedMarks").GetDecimal());
        Assert.Contains(mcq.GetProperty("options").EnumerateArray(), o => o.GetProperty("isCorrect").GetBoolean() && o.GetProperty("selected").GetBoolean());

        // Other instructors see nothing; students cannot use the instructor endpoints.
        var stranger = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/review", stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{seeded.ExamId}/attempts", stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/review", token)).StatusCode);

        // Before the end: no release.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/results/release", instructor), HttpStatusCode.Conflict, ErrorCodes.ResultsNotReady)) { }

        using (factory.Clock.Advance(TimeSpan.FromMinutes(61)))
        {
            // Essay and code still need marks.
            using (await AssertProblemAsync(await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/results/release", instructor), HttpStatusCode.Conflict, ErrorCodes.ResultsNotReady)) { }

            using (await AssertProblemAsync(await SendAsync(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}/marks", instructor, new { marks = 5 }),
                HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
            var essay = (await JsonAsync(await SendAsync(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.EssayId}/marks", instructor, new { marks = 2.5, feedback = "Good, but give an example." }))).RootElement;
            Assert.Equal("Pending", essay.GetProperty("gradingStatus").GetString());
            var code = (await JsonAsync(await SendAsync(HttpMethod.Put, $"/api/attempts/{attemptId}/answers/{seeded.CodeId}/marks", instructor, new { marks = 4 }))).RootElement;
            Assert.Equal("Graded", code.GetProperty("gradingStatus").GetString());
            Assert.Equal(8.5m, code.GetProperty("totalScore").GetDecimal());

            // Not visible to the student before release.
            using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/result", token), HttpStatusCode.NotFound, ErrorCodes.ResultNotAvailable)) { }

            var released = await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/results/release", instructor);
            Assert.Equal(HttpStatusCode.OK, released.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/results/release", instructor)).StatusCode);

            // The student's results, from any client (here without the website origin).
            var mine = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/results", token))).RootElement;
            var summary = Assert.Single(mine.GetProperty("items").EnumerateArray());
            Assert.Equal(8.5m, summary.GetProperty("score").GetDecimal());
            Assert.Equal(94.44m, summary.GetProperty("percent").GetDecimal());
            var resultRaw = await (await SendAsync(HttpMethod.Get, $"/api/attempts/{attemptId}/result", token)).Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("isCorrect", resultRaw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(HiddenInput, resultRaw);
            Assert.DoesNotContain(ModelAnswer, resultRaw);
            Assert.Contains("Good, but give an example.", resultRaw);
            var exam = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{seeded.ExamId}", token))).RootElement;
            Assert.True(exam.GetProperty("resultAvailable").GetBoolean());

            var report = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/exams/{seeded.ExamId}/report", instructor))).RootElement;
            Assert.Equal(1, report.GetProperty("eligibleStudents").GetInt32());
            Assert.Equal(1, report.GetProperty("graded").GetInt32());
            Assert.Equal(8.5m, report.GetProperty("averageScore").GetDecimal());
            Assert.Equal(3, report.GetProperty("questions").GetArrayLength());

            var csv = await SendAsync(HttpMethod.Get, $"/api/exams/{seeded.ExamId}/report/attempts.csv", instructor);
            Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
            var text = await csv.Content.ReadAsStringAsync(Ct);
            Assert.Contains(student.Email!, text);
            Assert.Contains("8.5", text);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.AuditLog.AnyAsync(e => e.Action == "attempt.grade_answer" && e.TargetId == attemptId.ToString(), Ct));
        Assert.True(await db.AuditLog.AnyAsync(e => e.Action == "exam.release_results" && e.TargetId == seeded.ExamId.ToString(), Ct));
    }

    // ---- helpers ----

    private sealed record SeededExam(Guid ExamId, Guid McqId, Guid CorrectOptionId, Guid WrongOptionId, Guid EssayId, Guid CodeId, ApplicationUser Instructor);

    private sealed record SeededQuestion(Question Question, List<QuestionOption> Options, List<CodeTestCase> Tests);

    // An exam that started 10 minutes ago and lasts 60, with an MCQ (2 marks), an essay (3) and a code question (4).
    private async Task<SeededExam> SeedOpenExamAsync(Guid studentId)
    {
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        var exam = NewOpenExam(instructor.Id);
        var mcq = McqQuestion(exam.Id, 1, 2, correct: [true, false]);
        var essay = new SeededQuestion(new Question { Id = Guid.NewGuid(), ExamId = exam.Id, Type = QuestionType.Essay, Text = "Explain normalization.", Marks = 3, Position = 2, ModelAnswer = ModelAnswer }, [], []);
        var codeQuestion = new Question
        {
            Id = Guid.NewGuid(), ExamId = exam.Id, Type = QuestionType.Code, Text = "Print the sum.", Marks = 4, Position = 3,
            CodeLanguages = "python,cpp", DefaultLanguage = "python",
        };
        var code = new SeededQuestion(codeQuestion, [], [
            new CodeTestCase { Id = Guid.NewGuid(), QuestionId = codeQuestion.Id, Input = "1 2", ExpectedOutput = "3", Position = 1 },
            new CodeTestCase { Id = Guid.NewGuid(), QuestionId = codeQuestion.Id, Input = HiddenInput, ExpectedOutput = "x", IsHidden = true, Position = 2 },
        ]);
        await SaveAsync(exam, studentId, [mcq, essay, code]);
        return new SeededExam(exam.Id, mcq.Question.Id, mcq.Options[0].Id, mcq.Options[1].Id, essay.Question.Id, codeQuestion.Id, instructor);
    }

    private static Exam NewOpenExam(Guid instructorId)
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMinutes(-10);
        return new Exam
        {
            Id = Guid.NewGuid(), InstructorId = instructorId, Title = "Taking test", StartsAt = start, DurationMinutes = 60, WarningLimit = 20,
            Status = ExamStatus.Published, PublishedAt = start.AddDays(-1), AccessMode = ExamAccessMode.SpecificStudents,
        };
    }

    private static SeededQuestion McqQuestion(Guid examId, int position, decimal marks, bool[] correct)
    {
        var question = new Question { Id = Guid.NewGuid(), ExamId = examId, Type = QuestionType.Mcq, Text = $"Question {position}", Marks = marks, Position = position };
        var options = correct.Select((isCorrect, i) => new QuestionOption { Id = Guid.NewGuid(), QuestionId = question.Id, Text = $"Option {i + 1}", IsCorrect = isCorrect, Position = i + 1 }).ToList();
        return new SeededQuestion(question, options, []);
    }

    private async Task SaveAsync(Exam exam, Guid studentId, IEnumerable<SeededQuestion> questions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Exams.Add(exam);
        foreach (var q in questions)
        {
            db.Questions.Add(q.Question);
            db.QuestionOptions.AddRange(q.Options);
            db.CodeTestCases.AddRange(q.Tests);
        }

        db.ExamStudentAssignments.Add(new ExamStudentAssignment { ExamId = exam.Id, StudentId = studentId, AssignedAt = exam.PublishedAt!.Value });
        await db.SaveChangesAsync(Ct);
    }

    // Logs in from the website (the browser sends the Origin header).
    private async Task<Session> WebLoginAsync(ApplicationUser user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", ApiFactory.WebOrigin);
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = Password }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await SessionFromAsync(response);
    }

    // Consents to proctoring (as the website does before the system check), then starts or resumes the attempt.
    private async Task<HttpResponseMessage> StartAsync(Guid examId, string token)
    {
        await Web(HttpMethod.Post, $"/api/exams/{examId}/consent", token, new { accepted = true });
        return await Web(HttpMethod.Post, $"/api/exams/{examId}/attempts", token);
    }

    private Task<HttpResponseMessage> Web(HttpMethod method, string path, string token, object? body = null) =>
        SendAsync(method, path, token, body, ApiFactory.WebOrigin);

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null, string? origin = null, string? fetchSite = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        if (fetchSite is not null)
            request.Headers.Add("Sec-Fetch-Site", fetchSite);
        return client.SendAsync(request, Ct);
    }

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
