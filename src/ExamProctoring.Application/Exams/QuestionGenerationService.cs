using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Practice;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Exams;

// POST /api/exams/{id}/questions/generate (Phase 13, TL-D, Q16): the instructor asks the AI provider for multiple-choice
// questions from a lecture file or pasted text, for one exam they manage that has not started. Nothing is stored: the
// response is a preview the instructor reviews, edits and adds one by one with POST /api/exams/{id}/questions (D7: AI
// output is always reviewed before it can reach students). Uses the provider configured in PracticeGeneration:Provider;
// with no provider the answer is 503 ai_not_configured, never invented questions. The source text and the questions are
// never logged.
public sealed class QuestionGenerationService(
    IAppDbContext db,
    IPracticeQuestionGenerator generator,
    ILectureTextExtractor extractor,
    IOptions<PracticeOptions> options,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<QuestionGenerationService> logger)
{
    public const int DefaultQuestionCount = 10;
    public const int DefaultOptionsPerQuestion = 4;
    public const int TitleMaxLength = 200;

    public async Task<Result<GeneratedQuestionsResponse>> GenerateAsync(string examId, GenerateQuestionsRequest request, CancellationToken ct)
    {
        var settings = options.Value;
        var errors = new Dictionary<string, string[]>();
        var count = request.QuestionCount ?? DefaultQuestionCount;
        var difficulty = (request.Difficulty ?? "mixed").Trim().ToLowerInvariant();
        var language = (request.Language ?? "en").Trim().ToLowerInvariant();
        var optionsPerQuestion = request.OptionsPerQuestion ?? DefaultOptionsPerQuestion;
        if (count < PracticeQuestionRules.MinCount || count > settings.MaxQuestionCount)
            errors["questionCount"] = [$"The number of questions must be between 1 and {settings.MaxQuestionCount}."];
        if (!CreatePracticeExamRequest.Difficulties.Contains(difficulty))
            errors["difficulty"] = ["Difficulty must be easy, medium, hard or mixed."];
        if (!CreatePracticeExamRequest.Languages.Contains(language))
            errors["language"] = ["Language must be en or ar."];
        if (optionsPerQuestion is < PracticeQuestionRules.MinOptions or > PracticeQuestionRules.MaxOptions)
            errors["optionsPerQuestion"] = [$"Options per question must be between {PracticeQuestionRules.MinOptions} and {PracticeQuestionRules.MaxOptions}."];
        var hasFile = request.File is { Content.Length: > 0 };
        var hasText = !string.IsNullOrWhiteSpace(request.Text);
        if (hasFile == hasText)
            errors["file"] = ["Send either a lecture file (PDF or .docx) or the text, not both."];
        else if (hasFile && request.File!.Content.Length > PracticeOptions.MaxLectureBytes)
            errors["file"] = [$"The file must be at most {PracticeOptions.MaxLectureBytes / (1024 * 1024)} MB."];
        else if (hasText && request.Text!.Length > settings.MaxSourceCharacters * 2)
            errors["text"] = [$"The text must be at most {settings.MaxSourceCharacters * 2} characters."];
        if (errors.Count > 0)
            return Fail(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        if (!Guid.TryParse(examId, out var id))
            return Fail(ExamNotFound());
        var now = clock.UtcNow;
        var exam = await db.Exams.ManagedBy(db, currentUser.UserId).AsNoTracking()
            .Where(e => e.Id == id).Select(e => new { e.Id, e.Title, e.Status, e.StartsAt }).SingleOrDefaultAsync(ct);
        if (exam is null)
            return Fail(ExamNotFound());
        if (exam.Status is not (ExamStatus.Draft or ExamStatus.Published) || exam.StartsAt <= now)
            return Fail(new AppError(ErrorCodes.ExamNotEditable, "Questions can be added only before the exam starts."));
        if (!generator.IsEnabled)
            return Fail(new AppError(ErrorCodes.AiNotConfigured, "AI question generation is not configured on this server."));

        string text;
        if (hasFile)
        {
            var extracted = extractor.Extract(request.File!.Content, settings.MaxPdfPages, settings.MaxSourceCharacters * 2, ct);
            switch (extracted.Failure)
            {
                case LectureTextResult.Unsupported:
                    return Fail(new AppError(ErrorCodes.ImportFileUnsupported,
                        "Upload a PDF or Word (.docx) file. Old .doc files and password-protected Word files are not supported."));
                case LectureTextResult.TooManyPages:
                    return Fail(new AppError(ErrorCodes.ImportFileUnreadable, $"The PDF has more than {settings.MaxPdfPages} pages."));
                case not null:
                    return Fail(new AppError(ErrorCodes.ImportFileUnreadable, "The file could not be read. It may be damaged or password-protected."));
            }

            text = PracticeService.Normalize(extracted.Text);
        }
        else
        {
            text = PracticeService.Normalize(request.Text!);
        }

        if (text.Length < settings.MinSourceCharacters)
            return Fail(new AppError(ErrorCodes.LectureTextInsufficient,
                "Not enough text to write questions from. A scanned PDF has no text layer."));
        var truncated = text.Length > settings.MaxSourceCharacters;
        if (truncated)
            text = text[..settings.MaxSourceCharacters];

        var allowMultiple = request.AllowMultipleAnswers ?? false;
        GeneratedQuestionSet generated;
        try
        {
            generated = await generator.GenerateAsync(new PracticeGenerationRequest(
                exam.Title.Length <= TitleMaxLength ? exam.Title : exam.Title[..TitleMaxLength], text, language, count, difficulty,
                optionsPerQuestion, allowMultiple), ct);
        }
        catch (PracticeGenerationException exception)
        {
            logger.LogWarning("Question generation for exam {ExamId} failed: {FailureCode} (provider {Provider}).", exam.Id, exception.Code, generator.Provider);
            return Fail(exception.Code switch
            {
                PracticeGenerationException.SourceInsufficient => new AppError(ErrorCodes.LectureTextInsufficient,
                    "The AI provider found too little content to write questions from."),
                PracticeGenerationException.SourceTooLong => new AppError(ErrorCodes.ValidationFailed, "The text is too long for the question generator.",
                    new Dictionary<string, string[]> { ["text"] = ["The text is too long for the question generator."] }),
                _ => new AppError(ErrorCodes.AiFailed, "The AI provider could not write questions now. Try again later."),
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Only the type: a message could carry provider output.
            logger.LogError("Question generation for exam {ExamId}: the generator failed unexpectedly ({ExceptionType}).", exam.Id, exception.GetType().FullName);
            return Fail(new AppError(ErrorCodes.AiFailed, "The AI provider could not write questions now. Try again later."));
        }

        var accepted = PracticeQuestionRules.Accept(generated.Questions ?? [], allowMultiple, count);
        if (accepted.Count == 0)
            return Fail(new AppError(ErrorCodes.AiFailed, "The AI provider returned no usable questions. Try again or change the text."));

        logger.LogInformation("Instructor {InstructorId} generated {Count} question(s) for exam {ExamId} (provider {Provider}); nothing stored.",
            currentUser.UserId, accepted.Count, exam.Id, generator.Provider);
        var questions = accepted.Select(q => new GeneratedQuestionPreview(
            nameof(QuestionType.Mcq), q.Text,
            [.. q.Options.Select(o => new QuestionOptionRequest(o.Text, o.IsCorrect))],
            q.Type == PracticeQuestionData.Multi, q.Explanation, q.Difficulty)).ToList();
        return Result<GeneratedQuestionsResponse>.Success(new GeneratedQuestionsResponse(
            exam.Id, generator.Provider, generated.Model, count, truncated, questions));
    }

    private static Result<GeneratedQuestionsResponse> Fail(AppError error) => Result<GeneratedQuestionsResponse>.Failure(error);

    private static AppError ExamNotFound() => new(ErrorCodes.ExamNotFound, "The exam was not found.");
}

// multipart/form-data: file (PDF or .docx) or text, questionCount (default 10), difficulty (easy, medium, hard, mixed),
// language (en, ar), optionsPerQuestion (2 to 6, default 4), allowMultipleAnswers (default false).
public sealed record GenerateQuestionsRequest(
    UploadedFile? File,
    string? Text,
    int? QuestionCount,
    string? Difficulty,
    string? Language,
    int? OptionsPerQuestion,
    bool? AllowMultipleAnswers)
{
    public override string ToString() => $"GenerateQuestionsRequest {{ QuestionCount = {QuestionCount}, HasFile = {File is not null}, TextLength = {Text?.Length ?? 0} }}";
}

// Not saved. Type is always Mcq; Text and Options can be sent as they are (after review) to POST /api/exams/{id}/questions
// with the marks the instructor chooses. MultipleAnswers: more than one option is correct. Explanation is for the
// instructor only (it is not part of the question).
public sealed record GeneratedQuestionPreview(
    string Type,
    string Text,
    IReadOnlyList<QuestionOptionRequest> Options,
    bool MultipleAnswers,
    string? Explanation,
    string? Difficulty);

// Truncated: only the beginning of a long source was used.
public sealed record GeneratedQuestionsResponse(
    Guid ExamId,
    string Provider,
    string? Model,
    int RequestedCount,
    bool SourceTruncated,
    IReadOnlyList<GeneratedQuestionPreview> Questions)
{
    public string Note { get; init; } = "Not saved. Review each question, then add it with POST /api/exams/{id}/questions.";
}
