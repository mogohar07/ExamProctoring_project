using System.Net;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// FR-31: the collusion report. Pairs of attempts with unusually similar essay or code answers, for the exam's instructor
// only and only after the exam has ended.
public sealed partial class StudentExamTests
{
    private const string CopiedEssay =
        "Normalization organizes the columns and tables of a relational database to reduce redundancy and improve data integrity across the whole schema";

    private const string OwnEssay =
        "A database is normalized by splitting large tables into smaller related ones, so every fact is stored once and updates cannot leave contradictions";

    [Fact]
    public async Task CollusionReport_FlagsSimilarAnswers_ForTheInstructorAfterTheExamEnds()
    {
        var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
        var first = await _api.CreateUserAsync(RoleNames.Student);
        var second = await _api.CreateUserAsync(RoleNames.Student);
        var third = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructorUser.Id);
        var mcq = McqQuestion(exam.Id, 1, 1, correct: [true, false]);
        var essay = new SeededQuestion(new Question { Id = Guid.NewGuid(), ExamId = exam.Id, Type = QuestionType.Essay, Text = "Explain normalization.", Marks = 3, Position = 2 }, [], []);
        await SaveAsync(exam, first.Id, [mcq, essay]);

        var a = await SubmittedAttemptAsync(exam, first.Id, essay.Question.Id, CopiedEssay);
        var b = await SubmittedAttemptAsync(exam, second.Id, essay.Question.Id, CopiedEssay.ToUpperInvariant() + "!");
        await SubmittedAttemptAsync(exam, third.Id, essay.Question.Id, OwnEssay);

        var instructor = (await _api.LoginAsync(instructorUser)).AccessToken;
        var stranger = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        var student = (await _api.LoginAsync(first)).AccessToken;
        var path = $"/api/exams/{exam.Id}/collusion";

        // Before the end: answers can still change.
        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, path, instructor), HttpStatusCode.Conflict, ErrorCodes.ExamNotEnded)) { }

        using (factory.Clock.Advance(TimeSpan.FromMinutes(61)))
        {
            var report = (await JsonAsync(await SendAsync(HttpMethod.Get, path, instructor))).RootElement;
            Assert.Equal(3, report.GetProperty("attempts").GetInt32());
            Assert.Equal(1, report.GetProperty("flaggedPairs").GetInt32());
            Assert.Equal(80, report.GetProperty("thresholdPercent").GetInt32());

            // Only the essay is analysed (MCQs are not text).
            var question = Assert.Single(report.GetProperty("questions").EnumerateArray());
            Assert.Equal(essay.Question.Id, question.GetProperty("questionId").GetGuid());
            Assert.Equal(3, question.GetProperty("answersCompared").GetInt32());
            var pair = Assert.Single(question.GetProperty("pairs").EnumerateArray());
            Assert.Equal(100, pair.GetProperty("similarityPercent").GetInt32());
            var flagged = new[] { pair.GetProperty("attemptAId").GetGuid(), pair.GetProperty("attemptBId").GetGuid() };
            Assert.Equal(new[] { a, b }.Order(), flagged.Order());
            var students = new[] { pair.GetProperty("studentAId").GetGuid(), pair.GetProperty("studentBId").GetGuid() };
            Assert.Equal(new[] { first.Id, second.Id }.Order(), students.Order());

            // Nobody else: another instructor (404) and students (403).
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, path, stranger)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, path, student)).StatusCode);
        }
    }

    [Fact]
    public async Task CollusionReport_IsNotAvailableForADraftExam_OrAnUnknownOne()
    {
        var instructorUser = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var exam = NewOpenExam(instructorUser.Id);
        exam.StartsAt = exam.StartsAt.AddDays(-2);
        exam.Status = ExamStatus.Draft;
        await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
        var instructor = (await _api.LoginAsync(instructorUser)).AccessToken;

        using (await AssertProblemAsync(await SendAsync(HttpMethod.Get, $"/api/exams/{exam.Id}/collusion", instructor), HttpStatusCode.Conflict, ErrorCodes.ExamNotEnded)) { }
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/exams/{Guid.NewGuid()}/collusion", instructor)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/exams/not-a-guid/collusion", instructor)).StatusCode);
    }

    // A submitted attempt with one essay answer, written directly.
    private async Task<Guid> SubmittedAttemptAsync(Exam exam, Guid studentId, Guid essayId, string text)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var attempt = new ExamAttempt
        {
            Id = Guid.NewGuid(), ExamId = exam.Id, StudentId = studentId, StartedAt = exam.StartsAt, Deadline = exam.EndsAt,
            SubmittedAt = exam.StartsAt.AddMinutes(30), Status = AttemptStatus.Submitted, QuestionOrder = essayId.ToString(), ClientKind = "web",
        };
        db.ExamAttempts.Add(attempt);
        db.AttemptAnswers.Add(new AttemptAnswer { Id = Guid.NewGuid(), AttemptId = attempt.Id, QuestionId = essayId, TextAnswer = text, SavedAt = exam.StartsAt.AddMinutes(20) });
        await db.SaveChangesAsync(Ct);
        return attempt.Id;
    }
}
