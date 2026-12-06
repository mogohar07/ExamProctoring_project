using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Practice;
using ExamProctoring.Domain.Practice;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Sprint 3 AI self-assessment: lecture upload (PDF and Word, text only), practice exam generation in the background with
// FakePracticeGenerator, taking it with an immediate result, history, privacy, limits, and failures that are recorded,
// never invented. Generation passes are run directly (PracticeGenerationService), as the background worker would.
[Collection(ApiCollection.Name)]
public sealed class PracticeTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lectures_PdfAndWord_KeepOnlyTheText_AndBadFilesAreRefused()
    {
        var token = await StudentTokenAsync();
        var pdf = TestLectures.Pdf(TestLectures.Lines("Lecture 3: Normalization"));

        var created = await UploadAsync(token, pdf, "lecture-3.pdf");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var lecture = (await JsonAsync(created)).RootElement;
        Assert.Equal("pdf", lecture.GetProperty("fileType").GetString());
        Assert.Equal("lecture-3.pdf", lecture.GetProperty("fileName").GetString());
        Assert.Equal("lecture-3", lecture.GetProperty("title").GetString());
        Assert.False(lecture.GetProperty("truncated").GetBoolean());
        Assert.InRange(lecture.GetProperty("textLength").GetInt32(), 800, 2000);
        Assert.False(lecture.TryGetProperty("text", out _));
        var text = await LectureTextAsync(lecture.GetProperty("id").GetGuid());
        Assert.Contains("Second normal form removes partial dependencies", text);

        var docx = await UploadAsync(token, TestLectures.Docx(TestLectures.Lines("Lecture 4: Transactions")), "week4.docx", "Week 4");
        Assert.Equal(HttpStatusCode.Created, docx.StatusCode);
        var word = (await JsonAsync(docx)).RootElement;
        Assert.Equal("docx", word.GetProperty("fileType").GetString());
        Assert.Equal("Week 4", word.GetProperty("title").GetString());
        Assert.Contains("Lecture 4: Transactions", await LectureTextAsync(word.GetProperty("id").GetGuid()));

        // The same file twice; not a PDF or Word file; a macro-enabled document; a damaged PDF; a scan without text.
        using (await AssertProblemAsync(await UploadAsync(token, pdf, "again.pdf"), HttpStatusCode.Conflict, ErrorCodes.DuplicateLecture)) { }
        using (await AssertProblemAsync(await UploadAsync(token, TestImages.Face(), "photo.pdf"), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnsupported)) { }
        using (await AssertProblemAsync(await UploadAsync(token, Encoding.UTF8.GetBytes(string.Join('\n', TestLectures.Lines("Plain text"))), "notes.txt"), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnsupported)) { }
        using (await AssertProblemAsync(await UploadAsync(token, TestLectures.MacroDocx(TestLectures.Lines("Macro")), "macro.docm"), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnsupported)) { }
        using (await AssertProblemAsync(await UploadAsync(token, Encoding.ASCII.GetBytes("%PDF-1.7\nthis is not really a pdf"), "broken.pdf"), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnreadable)) { }
        using (await AssertProblemAsync(await UploadAsync(token, TestLectures.Pdf(["Only a title"]), "scan.pdf"), (HttpStatusCode)422, ErrorCodes.LectureTextInsufficient)) { }
        using (await AssertProblemAsync(await UploadAsync(token, TestLectures.Pdf(TestLectures.Lines("Long"), pages: 301), "long.pdf"), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnreadable)) { }
        // Size, missing file, title.
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await UploadAsync(token, new byte[PracticeOptions.MaxLectureBytes + 1], "big.pdf")).StatusCode);
        using (await AssertProblemAsync(await Client(token).PostAsync("/api/practice/lectures", new MultipartFormDataContent { { new StringContent("x"), "title" } }, Ct), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await UploadAsync(token, TestLectures.Pdf(TestLectures.Lines("Title")), "t.pdf", new string('t', 201)), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        var list = (await JsonAsync(await Client(token).GetAsync("/api/practice/lectures", Ct))).RootElement;
        Assert.Equal(["Week 4", "lecture-3"], list.EnumerateArray().Select(l => l.GetProperty("title").GetString()));

        // Private: another student sees nothing and cannot delete; instructors have no access.
        var other = await StudentTokenAsync();
        Assert.Empty((await JsonAsync(await Client(other).GetAsync("/api/practice/lectures", Ct))).RootElement.EnumerateArray());
        using (await AssertProblemAsync(await Client(other).DeleteAsync($"/api/practice/lectures/{lecture.GetProperty("id").GetGuid()}", Ct), HttpStatusCode.NotFound, ErrorCodes.LectureNotFound)) { }
        var instructor = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(instructor).GetAsync("/api/practice/lectures", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/practice/lectures", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Client(token).DeleteAsync($"/api/practice/lectures/{lecture.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        Assert.Single((await JsonAsync(await Client(token).GetAsync("/api/practice/lectures", Ct))).RootElement.EnumerateArray());
    }

    [Fact]
    public async Task LongLecture_KeepsItsBeginning_AndSaysSo()
    {
        var token = await StudentTokenAsync();
        var lines = Enumerable.Range(1, 900).Select(i => $"Paragraph {i}: " + new string('x', 90)).ToList();
        var created = await UploadAsync(token, TestLectures.Docx(lines), "long.docx");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var lecture = (await JsonAsync(created)).RootElement;
        Assert.True(lecture.GetProperty("truncated").GetBoolean());
        Assert.Equal(60_000, lecture.GetProperty("textLength").GetInt32());
        Assert.StartsWith("Paragraph 1: ", await LectureTextAsync(lecture.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task Generation_WhileDisabled_IsRefused_AndNothingIsQueued()
    {
        var token = await StudentTokenAsync();
        var lectureId = await UploadLectureAsync(token, "Disabled");
        using (await AssertProblemAsync(await CreateExamAsync(token, new { lectureId }), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiNotConfigured)) { }
        Assert.Equal(0, (await JsonAsync(await Client(token).GetAsync("/api/practice/exams", Ct))).RootElement.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task PracticeExam_IsGenerated_Taken_AndGradedAtOnce_Privately()
    {
        using var on = PracticeOn();
        var token = await StudentTokenAsync();
        var lectureId = await UploadLectureAsync(token, "Normalization");

        // Field checks, and another student's lecture.
        using (var invalid = await AssertProblemAsync(await CreateExamAsync(token, new { lectureId, questionCount = 31, difficulty = "extreme", language = "fr", optionsPerQuestion = 7 }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
        {
            var errors = invalid.RootElement.GetProperty("errors");
            foreach (var field in new[] { "questionCount", "difficulty", "language", "optionsPerQuestion" })
                Assert.True(errors.TryGetProperty(field, out _), field);
        }
        var other = await StudentTokenAsync();
        using (await AssertProblemAsync(await CreateExamAsync(other, new { lectureId }), HttpStatusCode.NotFound, ErrorCodes.LectureNotFound)) { }

        var created = await CreateExamAsync(token, new { lectureId, questionCount = 6, difficulty = "hard", language = "ar", allowMultipleAnswers = true });
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var pending = (await JsonAsync(created)).RootElement;
        var examId = pending.GetProperty("id").GetGuid();
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        Assert.Equal("Practice: Normalization", pending.GetProperty("title").GetString());
        Assert.EndsWith($"/api/practice/exams/{examId}", created.Headers.Location?.ToString());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("questions").ValueKind);
        using (await AssertProblemAsync(await SubmitAsync(token, examId, new { answers = Array.Empty<object>() }), HttpStatusCode.Conflict, ErrorCodes.PracticeExamNotReady)) { }

        // The generator gets the stored lecture text and the student's choices.
        var before = factory.Practice.Requests.Count;
        await ProcessQueueAsync();
        var request = factory.Practice.Requests.Skip(before).Single();
        Assert.Equal(await LectureTextAsync(lectureId), request.Text);
        Assert.Equal(("ar", 6, "hard", 4, true), (request.Language, request.QuestionCount, request.Difficulty, request.OptionsPerQuestion, request.AllowMultipleAnswers));

        // Ready: questions without the answers.
        var exam = (await JsonAsync(await Client(token).GetAsync($"/api/practice/exams/{examId}", Ct))).RootElement;
        Assert.Equal("Ready", exam.GetProperty("status").GetString());
        Assert.Equal(6, exam.GetProperty("questionCount").GetInt32());
        Assert.Equal("AiService", exam.GetProperty("provider").GetString());
        Assert.Equal("fake-model-1", exam.GetProperty("model").GetString());
        var questions = exam.GetProperty("questions").EnumerateArray().ToList();
        Assert.Equal([1, 2, 3, 4, 5, 6], questions.Select(q => q.GetProperty("position").GetInt32()));
        Assert.Equal([false, false, true, false, false, true], questions.Select(q => q.GetProperty("allowsMultipleAnswers").GetBoolean()));
        Assert.DoesNotContain("isCorrect", exam.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Because of section", exam.GetRawText());

        // Invalid answers are refused, nothing is stored.
        string Option(int question, string text) =>
            questions[question].GetProperty("options").EnumerateArray().Single(o => o.GetProperty("text").GetString() == text).GetProperty("id").GetString()!;
        string Question(int question) => questions[question].GetProperty("id").GetString()!;
        using (await AssertProblemAsync(await SubmitAsync(token, examId, new { answers = new[] { new { questionId = Guid.NewGuid().ToString(), selectedOptionIds = Array.Empty<string>() } } }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await SubmitAsync(token, examId, new { answers = new[] { new { questionId = Question(0), selectedOptionIds = new[] { Option(0, "Right 1"), Option(0, "Wrong 1a") } } } }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await SubmitAsync(token, examId, new { answers = new[] { new { questionId = Question(0), selectedOptionIds = new[] { Option(1, "Right 2") } } } }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await SubmitAsync(token, examId, new { answers = new[] { new { questionId = Question(0), selectedOptionIds = Array.Empty<string>() }, new { questionId = Question(0), selectedOptionIds = Array.Empty<string>() } } }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

        // Right: question 1 and the two-answer question 3. Wrong: question 2, and question 6 with only one of its two
        // answers. Unanswered: 4 and 5. Score 2 of 6.
        var first = await SubmitAsync(token, examId, new
        {
            answers = new[]
            {
                new { questionId = Question(0), selectedOptionIds = new[] { Option(0, "Right 1") } },
                new { questionId = Question(1), selectedOptionIds = new[] { Option(1, "Wrong 2b") } },
                new { questionId = Question(2), selectedOptionIds = new[] { Option(2, "Right 3"), Option(2, "Also right 3") } },
                new { questionId = Question(5), selectedOptionIds = new[] { Option(5, "Right 6") } },
            },
        });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var result = (await JsonAsync(first)).RootElement;
        Assert.Equal((2, 6, 33.33m), (result.GetProperty("correctCount").GetInt32(), result.GetProperty("questionCount").GetInt32(), result.GetProperty("percent").GetDecimal()));
        var graded = result.GetProperty("questions").EnumerateArray().ToList();
        Assert.Equal([true, false, true, false, false, false], graded.Select(q => q.GetProperty("correct").GetBoolean()));
        Assert.Equal("Because of section 2.", graded[1].GetProperty("explanation").GetString());
        Assert.Equal(["Right 2"], graded[1].GetProperty("options").EnumerateArray().Where(o => o.GetProperty("isCorrect").GetBoolean()).Select(o => o.GetProperty("text").GetString()));
        Assert.Equal([Option(1, "Wrong 2b")], graded[1].GetProperty("selectedOptionIds").EnumerateArray().Select(o => o.GetString()));
        var attemptId = result.GetProperty("id").GetGuid();
        Assert.Equal(result.GetRawText(), (await JsonAsync(await Client(token).GetAsync($"/api/practice/exams/{examId}/attempts/{attemptId}", Ct))).RootElement.GetRawText());

        // Again, all right.
        var all = questions.Select((q, i) => new
        {
            questionId = Question(i),
            selectedOptionIds = q.GetProperty("options").EnumerateArray().Where(o => o.GetProperty("text").GetString()!.Contains("ight")).Select(o => o.GetProperty("id").GetString()).ToArray(),
        }).ToArray();
        Assert.Equal(100m, (await JsonAsync(await SubmitAsync(token, examId, new { answers = all }))).RootElement.GetProperty("percent").GetDecimal());

        var history = (await JsonAsync(await Client(token).GetAsync($"/api/practice/exams/{examId}/attempts", Ct))).RootElement;
        Assert.Equal([100m, 33.33m], history.EnumerateArray().Select(a => a.GetProperty("percent").GetDecimal()));
        var listed = (await JsonAsync(await Client(token).GetAsync("/api/practice/exams", Ct))).RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.Equal((2, 100m, 100m), (listed.GetProperty("attempts").GetInt32(), listed.GetProperty("bestPercent").GetDecimal(), listed.GetProperty("latestPercent").GetDecimal()));
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("questions").ValueKind);

        // Separate from official results; reported on its own in the performance page.
        Assert.Empty((await JsonAsync(await Client(token).GetAsync("/api/me/results", Ct))).RootElement.GetProperty("items").EnumerateArray());
        var performance = (await JsonAsync(await Client(token).GetAsync("/api/me/performance", Ct))).RootElement;
        Assert.Equal(0, performance.GetProperty("official").GetProperty("results").GetInt32());
        var practice = performance.GetProperty("practice");
        // The average of 33.33 and 100 is 66.665, rounded to even like the official figures.
        Assert.Equal((1, 2, 66.66m, 100m, 100m), (practice.GetProperty("practiceExams").GetInt32(), practice.GetProperty("attempts").GetInt32(),
            practice.GetProperty("averagePercent").GetDecimal(), practice.GetProperty("bestPercent").GetDecimal(), practice.GetProperty("latestPercent").GetDecimal()));
        Assert.Equal(2, practice.GetProperty("recent").GetArrayLength());

        // Private.
        using (await AssertProblemAsync(await Client(other).GetAsync($"/api/practice/exams/{examId}", Ct), HttpStatusCode.NotFound, ErrorCodes.PracticeExamNotFound)) { }
        using (await AssertProblemAsync(await SubmitAsync(other, examId, new { answers = all }), HttpStatusCode.NotFound, ErrorCodes.PracticeExamNotFound)) { }
        using (await AssertProblemAsync(await Client(other).GetAsync($"/api/practice/exams/{examId}/attempts/{attemptId}", Ct), HttpStatusCode.NotFound, ErrorCodes.AttemptNotFound)) { }
        using (await AssertProblemAsync(await Client(other).DeleteAsync($"/api/practice/exams/{examId}", Ct), HttpStatusCode.NotFound, ErrorCodes.PracticeExamNotFound)) { }
        Assert.Equal(0, (await JsonAsync(await Client(other).GetAsync("/api/me/performance", Ct))).RootElement.GetProperty("practice").GetProperty("attempts").GetInt32());

        // Deleting the lecture keeps the practice exam; deleting the exam removes it with its attempts.
        Assert.Equal(HttpStatusCode.NoContent, (await Client(token).DeleteAsync($"/api/practice/lectures/{lectureId}", Ct)).StatusCode);
        var kept = (await JsonAsync(await Client(token).GetAsync($"/api/practice/exams/{examId}", Ct))).RootElement;
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("lectureId").ValueKind);
        Assert.Equal(6, kept.GetProperty("questions").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await Client(token).DeleteAsync($"/api/practice/exams/{examId}", Ct)).StatusCode);
        using (await AssertProblemAsync(await Client(token).GetAsync($"/api/practice/exams/{examId}", Ct), HttpStatusCode.NotFound, ErrorCodes.PracticeExamNotFound)) { }
        Assert.Equal(0, (await JsonAsync(await Client(token).GetAsync("/api/practice/exams", Ct))).RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await JsonAsync(await Client(token).GetAsync("/api/me/performance", Ct))).RootElement.GetProperty("practice").GetProperty("attempts").GetInt32());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.PracticeExams.SingleAsync(e => e.Id == examId, Ct);
        Assert.NotNull(row.DeletedAt);
        Assert.Null(row.QuestionsJson);
        Assert.False(await db.PracticeAttempts.AnyAsync(a => a.PracticeExamId == examId, Ct));
    }

    [Fact]
    public async Task GenerationFailures_AreRecorded_NeverInvented()
    {
        using var on = PracticeOn();
        var token = await StudentTokenAsync();

        async Task<JsonElement> GenerateAsync(string marker, int count = 3)
        {
            var lectureId = await UploadLectureAsync(token, "Topic " + Guid.NewGuid(), marker);
            var id = (await JsonAsync(await CreateExamAsync(token, new { lectureId, questionCount = count }))).RootElement.GetProperty("id").GetGuid();
            await ProcessQueueAsync();
            return (await JsonAsync(await Client(token).GetAsync($"/api/practice/exams/{id}", Ct))).RootElement;
        }

        foreach (var (marker, code) in new[]
                 {
                     ("[INSUFFICIENT]", PracticeGenerationException.SourceInsufficient),
                     ("[TOOLONG]", PracticeGenerationException.SourceTooLong),
                     ("[DOWN]", PracticeGenerationException.ProviderUnavailable),
                     ("[CRASH]", PracticeGenerationException.ProviderUnavailable),
                     ("[INVALID]", PracticeGenerationService.NoValidQuestions),
                 })
        {
            var failed = await GenerateAsync(marker);
            Assert.Equal("Failed", failed.GetProperty("status").GetString());
            Assert.Equal(code, failed.GetProperty("failureCode").GetString());
            Assert.False(string.IsNullOrWhiteSpace(failed.GetProperty("failureMessage").GetString()));
            Assert.Equal(0, failed.GetProperty("questionCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, failed.GetProperty("questions").ValueKind);
            using (await AssertProblemAsync(await SubmitAsync(token, failed.GetProperty("id").GetGuid(), new { answers = Array.Empty<object>() }), HttpStatusCode.Conflict, ErrorCodes.PracticeExamNotReady)) { }
        }

        // Invalid questions are dropped; the valid ones are kept and counted.
        var mixed = await GenerateAsync("[MIXED]", count: 3);
        Assert.Equal("Ready", mixed.GetProperty("status").GetString());
        Assert.Equal(3, mixed.GetProperty("questionCount").GetInt32());
        Assert.DoesNotContain("Broken", mixed.GetRawText());

        // The lecture was deleted before its turn.
        var lectureId = await UploadLectureAsync(token, "Gone");
        var queued = (await JsonAsync(await CreateExamAsync(token, new { lectureId }))).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await Client(token).DeleteAsync($"/api/practice/lectures/{lectureId}", Ct)).StatusCode);
        await ProcessQueueAsync();
        Assert.Equal(PracticeGenerationService.SourceDeleted,
            (await JsonAsync(await Client(token).GetAsync($"/api/practice/exams/{queued}", Ct))).RootElement.GetProperty("failureCode").GetString());
    }

    [Fact]
    public async Task Limits_DailyGenerations_Interrupted_AndProviderSwitchedOff()
    {
        using var on = PracticeOn();
        var token = await StudentTokenAsync();
        var lectureId = await UploadLectureAsync(token, "Limits");

        // Ten a day, deleted ones included.
        var ids = new List<Guid>();
        for (var i = 0; i < 10; i++)
            ids.Add((await JsonAsync(await CreateExamAsync(token, new { lectureId, questionCount = 1 }))).RootElement.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await Client(token).DeleteAsync($"/api/practice/exams/{ids[0]}", Ct)).StatusCode);
        using (await AssertProblemAsync(await CreateExamAsync(token, new { lectureId }), HttpStatusCode.TooManyRequests, ErrorCodes.PracticeDailyLimit)) { }
        await ProcessQueueAsync();
        using (factory.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1)))
            Assert.Equal(HttpStatusCode.Accepted, (await CreateExamAsync(token, new { lectureId, questionCount = 1 })).StatusCode);
        await ProcessQueueAsync();
        // The deleted one was never generated.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(PracticeExamStatus.Pending, (await db.PracticeExams.SingleAsync(e => e.Id == ids[0], Ct)).Status);
        }

        // A generation left running by a stopped API is failed as interrupted.
        var other = await StudentTokenAsync();
        var otherLecture = await UploadLectureAsync(other, "Interrupted");
        var stuck = (await JsonAsync(await CreateExamAsync(other, new { lectureId = otherLecture }))).RootElement.GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var startedAt = DateTimeOffset.UtcNow.AddMinutes(-16);
            await db.PracticeExams.Where(e => e.Id == stuck).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, PracticeExamStatus.Generating).SetProperty(e => e.GenerationStartedAt, startedAt), Ct);
        }
        await ProcessQueueAsync();
        Assert.Equal(PracticeGenerationService.Interrupted,
            (await JsonAsync(await Client(other).GetAsync($"/api/practice/exams/{stuck}", Ct))).RootElement.GetProperty("failureCode").GetString());

        // Queued, then the provider is switched off: failed, not left waiting.
        var waiting = (await JsonAsync(await CreateExamAsync(other, new { lectureId = otherLecture }))).RootElement.GetProperty("id").GetGuid();
        factory.Practice.Enabled = false;
        await ProcessQueueAsync();
        var off = (await JsonAsync(await Client(other).GetAsync($"/api/practice/exams/{waiting}", Ct))).RootElement;
        Assert.Equal(("Failed", PracticeGenerationException.ProviderUnavailable), (off.GetProperty("status").GetString(), off.GetProperty("failureCode").GetString()));
    }

    private IDisposable PracticeOn()
    {
        factory.Practice.Enabled = true;
        return new Off(factory.Practice);
    }

    private sealed class Off(FakePracticeGenerator generator) : IDisposable
    {
        public void Dispose() => generator.Enabled = false;
    }

    private async Task ProcessQueueAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PracticeGenerationService>().ProcessQueueAsync(100, Ct);
    }

    private async Task<string> StudentTokenAsync() => (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Student))).AccessToken;

    private async Task<Guid> UploadLectureAsync(string token, string topic, string marker = "")
    {
        var response = await UploadAsync(token, TestLectures.Pdf(TestLectures.Lines(topic, marker)), "lecture.pdf", topic);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<string> LectureTextAsync(Guid lectureId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().LectureSources.Where(l => l.Id == lectureId).Select(l => l.Text).SingleAsync(Ct);
    }

    private Task<HttpResponseMessage> UploadAsync(string token, byte[] file, string fileName, string? title = null)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", fileName);
        if (title is not null)
            form.Add(new StringContent(title), "title");
        return Client(token).PostAsync("/api/practice/lectures", form, Ct);
    }

    private Task<HttpResponseMessage> CreateExamAsync(string token, object body) =>
        Client(token).PostAsync("/api/practice/exams", Json(body), Ct);

    private Task<HttpResponseMessage> SubmitAsync(string token, Guid examId, object body) =>
        Client(token).PostAsync($"/api/practice/exams/{examId}/attempts", Json(body), Ct);

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
}
