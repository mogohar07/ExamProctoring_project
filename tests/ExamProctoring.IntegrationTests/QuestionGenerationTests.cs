using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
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

// Phase 13 (TL-D, Q16): instructors generate MCQs with the AI provider (FakePracticeGenerator here) for an exam they
// manage. The answer is a preview: nothing is stored until the instructor adds the reviewed questions. With no provider
// the answer is 503 and no question is invented.
[Collection(ApiCollection.Name)]
public sealed class QuestionGenerationTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GeneratedQuestions_AreAPreviewOnly_AndCanBeAddedAfterReview()
    {
        var (instructor, token) = await InstructorAsync();
        var exam = await DraftExamAsync(token, instructor.Id);
        factory.Practice.Enabled = true;
        try
        {
            var fromFile = await GenerateAsync(token, exam, file: TestLectures.Pdf(TestLectures.Lines("Normalization")), fields: new() { ["questionCount"] = "3", ["allowMultipleAnswers"] = "true", ["difficulty"] = "hard" });
            Assert.Equal(HttpStatusCode.OK, fromFile.StatusCode);
            var preview = (await JsonAsync(fromFile)).RootElement;
            Assert.Equal(exam, preview.GetProperty("examId").GetGuid());
            Assert.Equal("AiService", preview.GetProperty("provider").GetString());
            Assert.Equal("fake-model-1", preview.GetProperty("model").GetString());
            var questions = preview.GetProperty("questions").EnumerateArray().ToList();
            Assert.Equal(3, questions.Count);
            Assert.All(questions, q => Assert.Equal("Mcq", q.GetProperty("type").GetString()));
            Assert.True(questions[2].GetProperty("multipleAnswers").GetBoolean());
            Assert.Equal(2, questions[2].GetProperty("options").EnumerateArray().Count(o => o.GetProperty("isCorrect").GetBoolean()));
            var request = factory.Practice.Requests.Last();
            Assert.Equal(("hard", 3, true), (request.Difficulty, request.QuestionCount, request.AllowMultipleAnswers));
            Assert.Contains("Second normal form", request.Text);

            // Nothing stored.
            Assert.Equal(0, await QuestionCountAsync(exam));

            // The reviewed question goes through the normal endpoint, as sent back.
            var first = questions[0];
            var added = await SendAsync(HttpMethod.Post, $"/api/exams/{exam}/questions", token, new
            {
                type = first.GetProperty("type").GetString(),
                text = first.GetProperty("text").GetString() + " (edited)",
                marks = 2,
                options = first.GetProperty("options").EnumerateArray()
                    .Select(o => new { text = o.GetProperty("text").GetString(), isCorrect = o.GetProperty("isCorrect").GetBoolean() }).ToArray(),
            });
            Assert.True(added.IsSuccessStatusCode, await added.Content.ReadAsStringAsync(Ct));
            Assert.Equal(1, await QuestionCountAsync(exam));

            // Pasted text works too; invalid questions from the provider are dropped, never repaired.
            var fromText = await GenerateAsync(token, exam, fields: new() { ["text"] = string.Join('\n', TestLectures.Lines("Keys", "[MIXED]")), ["questionCount"] = "2" });
            Assert.Equal(2, (await JsonAsync(fromText)).RootElement.GetProperty("questions").GetArrayLength());
        }
        finally
        {
            factory.Practice.Enabled = false;
        }
    }

    [Fact]
    public async Task Generation_IsRefused_WhenItCannotBeTrusted()
    {
        var (instructor, token) = await InstructorAsync();
        var exam = await DraftExamAsync(token, instructor.Id);
        var text = string.Join('\n', TestLectures.Lines("Joins"));

        // No provider configured: 503, nothing invented.
        using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text }), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiNotConfigured)) { }

        factory.Practice.Enabled = true;
        try
        {
            // Both sources, or neither; bad numbers; too little text; an unsupported file.
            using (await AssertProblemAsync(await GenerateAsync(token, exam, file: TestLectures.Pdf(TestLectures.Lines("x")), fields: new() { ["text"] = text }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["questionCount"] = "3" }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text, ["questionCount"] = "0" }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text, ["questionCount"] = "many" }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text, ["language"] = "fr" }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = "Too short." }), (HttpStatusCode)422, ErrorCodes.LectureTextInsufficient)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, file: Encoding.UTF8.GetBytes(text)), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnsupported)) { }

            // The provider fails, or returns nothing usable.
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text + " [DOWN]" }), HttpStatusCode.BadGateway, ErrorCodes.AiFailed)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text + " [INVALID]" }), HttpStatusCode.BadGateway, ErrorCodes.AiFailed)) { }
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text + " [CRASH]" }), HttpStatusCode.BadGateway, ErrorCodes.AiFailed)) { }

            // Only for exams the instructor manages, before the exam starts; never for students.
            var (_, otherToken) = await InstructorAsync();
            using (await AssertProblemAsync(await GenerateAsync(otherToken, exam, fields: new() { ["text"] = text }), HttpStatusCode.NotFound, ErrorCodes.ExamNotFound)) { }
            await using (var scope = factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().Exams.Where(e => e.Id == exam)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.StartsAt, DateTimeOffset.UtcNow.AddMinutes(-5)), Ct);
            using (await AssertProblemAsync(await GenerateAsync(token, exam, fields: new() { ["text"] = text }), HttpStatusCode.Conflict, ErrorCodes.ExamNotEditable)) { }
            var student = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Student))).AccessToken;
            Assert.Equal(HttpStatusCode.Forbidden, (await GenerateAsync(student, exam, fields: new() { ["text"] = text })).StatusCode);
            Assert.Equal(0, await QuestionCountAsync(exam));
        }
        finally
        {
            factory.Practice.Enabled = false;
        }
    }

    // ---- helpers ----

    private async Task<Guid> DraftExamAsync(string token, Guid instructorId)
    {
        var course = await CourseSeeding.SeedCourseAsync(factory, instructorId);
        var response = await SendAsync(HttpMethod.Post, "/api/exams", token,
            new { title = "Generated exam", startsAt = DateTimeOffset.UtcNow.AddDays(2), durationMinutes = 60, settings = new { subjectId = course } });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> GenerateAsync(string token, Guid exam, byte[]? file = null, Dictionary<string, string>? fields = null)
    {
        var form = new MultipartFormDataContent();
        if (file is not null)
        {
            var content = new ByteArrayContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(content, "file", "lecture.pdf");
        }

        foreach (var (name, value) in fields ?? [])
            form.Add(new StringContent(value), name);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.PostAsync($"/api/exams/{exam}/questions/generate", form, Ct);
    }

    private async Task<int> QuestionCountAsync(Guid exam)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Questions.CountAsync(q => q.ExamId == exam, Ct);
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
