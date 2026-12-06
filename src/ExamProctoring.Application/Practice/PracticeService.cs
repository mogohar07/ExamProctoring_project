using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Practice;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Practice;

// Sprint 3 AI self-assessment, for students: upload lecture files, ask for practice exams generated from them, take a
// practice exam and see the result at once. Everything is private to its owner (another student's ids answer 404).
// Practice exams are not official exams: no assignment, no proctoring, no instructor, and they never appear in the
// official results. The questions are written in the background (PracticeGenerationService).
public sealed class PracticeService(
    IAppDbContext db,
    ILectureTextExtractor extractor,
    IPracticeQuestionGenerator generator,
    IOptions<PracticeOptions> options,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<PracticeService> logger)
{
    public const int DefaultQuestionCount = 10;
    public const int DefaultOptionsPerQuestion = 4;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // POST /api/practice/lectures (multipart: file, title?). Only the extracted text is kept, never the file.
    public async Task<Result<LectureResponse>> UploadLectureAsync(UploadedFile? file, string? title, CancellationToken ct)
    {
        var settings = options.Value;
        if (file is null || file.Content.Length == 0)
            return Failure<LectureResponse>(Field("file", "The lecture file is required."));
        if (file.Content.Length > PracticeOptions.MaxLectureBytes)
            return Failure<LectureResponse>(Field("file", $"The file must be at most {PracticeOptions.MaxLectureBytes / (1024 * 1024)} MB."));
        var cleanTitle = title?.Trim();
        if (cleanTitle is { Length: > LectureSource.TitleMaxLength } || (cleanTitle?.Any(char.IsControl) ?? false))
            return Failure<LectureResponse>(Field("title", $"The title must be at most {LectureSource.TitleMaxLength} characters, without control characters."));

        var me = currentUser.UserId;
        if (await db.LectureSources.CountAsync(l => l.OwnerId == me, ct) >= settings.MaxLecturesPerStudent)
            return Failure<LectureResponse>(new AppError(ErrorCodes.LectureLimitReached,
                $"You can keep at most {settings.MaxLecturesPerStudent} lectures. Delete one first."));
        var hash = Convert.ToHexStringLower(SHA256.HashData(file.Content));
        if (await db.LectureSources.AnyAsync(l => l.OwnerId == me && l.ContentSha256 == hash, ct))
            return Failure<LectureResponse>(new AppError(ErrorCodes.DuplicateLecture, "You already uploaded this file."));

        // Twice the limit, as normalising removes repeated spaces and blank lines.
        var extracted = extractor.Extract(file.Content, settings.MaxPdfPages, settings.MaxSourceCharacters * 2, ct);
        switch (extracted.Failure)
        {
            case LectureTextResult.Unsupported:
                return Failure<LectureResponse>(new AppError(ErrorCodes.ImportFileUnsupported,
                    "Upload a PDF or Word (.docx) file. Old .doc files and password-protected Word files are not supported."));
            case LectureTextResult.TooManyPages:
                return Failure<LectureResponse>(new AppError(ErrorCodes.ImportFileUnreadable, $"The PDF has more than {settings.MaxPdfPages} pages."));
            case not null:
                return Failure<LectureResponse>(new AppError(ErrorCodes.ImportFileUnreadable,
                    "The file could not be read. It may be damaged or password-protected."));
        }

        var text = Normalize(extracted.Text);
        if (text.Length < settings.MinSourceCharacters)
            return Failure<LectureResponse>(new AppError(ErrorCodes.LectureTextInsufficient,
                "Not enough text could be read from this file to write questions. A scanned PDF has no text layer."));
        var truncated = extracted.Incomplete || text.Length > settings.MaxSourceCharacters;
        if (truncated)
            text = text[..settings.MaxSourceCharacters];

        var lecture = new LectureSource
        {
            OwnerId = me,
            Title = string.IsNullOrEmpty(cleanTitle) ? TitleFrom(file.FileName) : cleanTitle,
            FileName = SafeFileName(file.FileName, extracted.FileType!),
            FileType = extracted.FileType!,
            SizeBytes = file.Content.Length,
            ContentSha256 = hash,
            Text = text,
            TextLength = text.Length,
            Truncated = truncated,
            UploadedAt = clock.UtcNow,
        };
        db.LectureSources.Add(lecture);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Student {StudentId} uploaded lecture {LectureId} ({FileType}, {Length} characters).", me, lecture.Id, lecture.FileType, lecture.TextLength);
        return Result<LectureResponse>.Success(Describe(lecture));
    }

    // GET /api/practice/lectures
    public async Task<Result<IReadOnlyList<LectureResponse>>> ListLecturesAsync(CancellationToken ct)
    {
        var lectures = await db.LectureSources.AsNoTracking().Where(l => l.OwnerId == currentUser.UserId)
            .OrderByDescending(l => l.UploadedAt).ThenBy(l => l.Id)
            .Select(l => new LectureResponse(l.Id, l.Title, l.FileName, l.FileType, l.SizeBytes, l.TextLength, l.Truncated, l.UploadedAt))
            .ToListAsync(ct);
        return Result<IReadOnlyList<LectureResponse>>.Success(lectures);
    }

    // DELETE /api/practice/lectures/{id}. Its practice exams and their history stay (their lectureId becomes null).
    public async Task<Result<bool>> DeleteLectureAsync(string lectureId, CancellationToken ct)
    {
        if (!Guid.TryParse(lectureId, out var id))
            return Failure<bool>(LectureNotFound());
        var deleted = await db.LectureSources.Where(l => l.Id == id && l.OwnerId == currentUser.UserId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? Failure<bool>(LectureNotFound()) : Result<bool>.Success(true);
    }

    // POST /api/practice/exams: queues a generation (202, status Pending). The questions are written in the background.
    public async Task<Result<PracticeExamResponse>> CreateExamAsync(CreatePracticeExamRequest request, CancellationToken ct)
    {
        var settings = options.Value;
        var errors = new Dictionary<string, string[]>();
        var count = request.QuestionCount ?? DefaultQuestionCount;
        var difficulty = (request.Difficulty ?? "mixed").Trim().ToLowerInvariant();
        var language = (request.Language ?? "en").Trim().ToLowerInvariant();
        var optionsPerQuestion = request.OptionsPerQuestion ?? DefaultOptionsPerQuestion;
        var title = request.Title?.Trim();
        if (!Guid.TryParse(request.LectureId, out var lectureId))
            errors["lectureId"] = ["Choose one of your lectures."];
        if (count < PracticeQuestionRules.MinCount || count > settings.MaxQuestionCount)
            errors["questionCount"] = [$"The number of questions must be between 1 and {settings.MaxQuestionCount}."];
        if (!CreatePracticeExamRequest.Difficulties.Contains(difficulty))
            errors["difficulty"] = ["Difficulty must be easy, medium, hard or mixed."];
        if (!CreatePracticeExamRequest.Languages.Contains(language))
            errors["language"] = ["Language must be en or ar."];
        if (optionsPerQuestion is < PracticeQuestionRules.MinOptions or > PracticeQuestionRules.MaxOptions)
            errors["optionsPerQuestion"] = [$"Options per question must be between {PracticeQuestionRules.MinOptions} and {PracticeQuestionRules.MaxOptions}."];
        if (title is { Length: > LectureSource.TitleMaxLength } || (title?.Any(char.IsControl) ?? false))
            errors["title"] = [$"The title must be at most {LectureSource.TitleMaxLength} characters, without control characters."];
        if (errors.Count > 0)
            return Failure<PracticeExamResponse>(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var me = currentUser.UserId;
        var lecture = await db.LectureSources.AsNoTracking().Where(l => l.Id == lectureId && l.OwnerId == me)
            .Select(l => new { l.Id, l.Title }).SingleOrDefaultAsync(ct);
        if (lecture is null)
            return Failure<PracticeExamResponse>(LectureNotFound());
        if (!generator.IsEnabled)
            return Failure<PracticeExamResponse>(new AppError(ErrorCodes.AiNotConfigured,
                "Practice exam generation is not configured on this server."));

        // Every request counts, including failed and deleted practice exams (each may have cost a provider call).
        var now = clock.UtcNow;
        var since = now.AddDays(-1);
        if (await db.PracticeExams.CountAsync(e => e.OwnerId == me && e.CreatedAt > since, ct) >= settings.MaxGenerationsPerDay)
            return Failure<PracticeExamResponse>(new AppError(ErrorCodes.PracticeDailyLimit,
                $"You can generate at most {settings.MaxGenerationsPerDay} practice exams per day. Try again later."));

        var defaultTitle = $"Practice: {lecture.Title}";
        var exam = new PracticeExam
        {
            OwnerId = me,
            LectureSourceId = lecture.Id,
            Title = !string.IsNullOrEmpty(title) ? title
                : defaultTitle.Length <= LectureSource.TitleMaxLength ? defaultTitle
                : lecture.Title,
            Status = PracticeExamStatus.Pending,
            RequestedQuestionCount = count,
            Difficulty = difficulty,
            Language = language,
            OptionsPerQuestion = optionsPerQuestion,
            AllowMultipleAnswers = request.AllowMultipleAnswers ?? false,
            CreatedAt = now,
        };
        db.PracticeExams.Add(exam);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Student {StudentId} requested practice exam {PracticeExamId} ({Count} questions, provider {Provider}).",
            me, exam.Id, count, generator.Provider);
        return Result<PracticeExamResponse>.Success(Describe(exam, [], withQuestions: false));
    }

    // GET /api/practice/exams?page=&pageSize=: the student's practice history, newest first.
    public async Task<Result<PracticeExamListResponse>> ListExamsAsync(int? page, int? pageSize, CancellationToken ct)
    {
        if (page is < 1 || pageSize is < 1 or > MaxPageSize)
            return Failure<PracticeExamListResponse>(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["page"] = [$"Page must be 1 or greater and page size between 1 and {MaxPageSize}."] }));
        var p = page ?? 1;
        var size = pageSize ?? DefaultPageSize;
        var query = Visible();
        var total = await query.CountAsync(ct);
        var exams = await query.OrderByDescending(e => e.CreatedAt).ThenBy(e => e.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
        var ids = exams.Select(e => e.Id).ToList();
        var attempts = await db.PracticeAttempts.AsNoTracking().Where(a => ids.Contains(a.PracticeExamId)).ToListAsync(ct);
        var items = exams.Select(e => Describe(e, attempts.Where(a => a.PracticeExamId == e.Id).ToList(), withQuestions: false)).ToList();
        return Result<PracticeExamListResponse>.Success(new PracticeExamListResponse(items, p, size, total));
    }

    // GET /api/practice/exams/{id}: status, and the questions (without answers) once Ready.
    public async Task<Result<PracticeExamResponse>> GetExamAsync(string examId, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam)
            return Failure<PracticeExamResponse>(PracticeExamNotFound());
        var attempts = await db.PracticeAttempts.AsNoTracking().Where(a => a.PracticeExamId == exam.Id).ToListAsync(ct);
        return Result<PracticeExamResponse>.Success(Describe(exam, attempts, withQuestions: true));
    }

    // DELETE /api/practice/exams/{id}: removes the questions and every attempt. The row stays, hidden, for the daily limit.
    public async Task<Result<bool>> DeleteExamAsync(string examId, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam)
            return Failure<bool>(PracticeExamNotFound());
        var now = clock.UtcNow;
        await db.PracticeAttempts.Where(a => a.PracticeExamId == exam.Id).ExecuteDeleteAsync(ct);
        await db.PracticeExams.Where(e => e.Id == exam.Id).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.DeletedAt, now)
            .SetProperty(e => e.QuestionsJson, (string?)null)
            .SetProperty(e => e.LectureSourceId, (Guid?)null), ct);
        return Result<bool>.Success(true);
    }

    // POST /api/practice/exams/{id}/attempts: grades at once and returns the result with the correct answers. Unanswered
    // questions count as wrong; a question is right only when exactly its correct options are selected.
    public async Task<Result<PracticeAttemptResponse>> SubmitAsync(string examId, PracticeSubmissionRequest request, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam)
            return Failure<PracticeAttemptResponse>(PracticeExamNotFound());
        if (exam.Status != PracticeExamStatus.Ready)
            return Failure<PracticeAttemptResponse>(new AppError(ErrorCodes.PracticeExamNotReady, "The practice exam is not ready."));

        var questions = Questions(exam);
        var byId = questions.ToDictionary(q => q.Id);
        var selections = new Dictionary<Guid, HashSet<Guid>>();
        var errors = new Dictionary<string, string[]>();
        var answersIn = request.Answers ?? [];
        if (answersIn.Count > questions.Count)
            errors["answers"] = ["There are more answers than questions."];
        foreach (var (answer, index) in answersIn.Take(questions.Count).Select((a, i) => (a, i)))
        {
            if (answer is null || !Guid.TryParse(answer.QuestionId, out var questionId) || !byId.TryGetValue(questionId, out var question))
            {
                errors[$"answers[{index}].questionId"] = ["Unknown question."];
                continue;
            }

            if (!selections.TryAdd(questionId, []))
            {
                errors[$"answers[{index}].questionId"] = ["The question is answered twice."];
                continue;
            }

            foreach (var raw in (answer.SelectedOptionIds ?? []).Take(PracticeQuestionRules.MaxOptions + 1))
            {
                if (!Guid.TryParse(raw, out var optionId) || question.Options.All(o => o.Id != optionId))
                    errors[$"answers[{index}].selectedOptionIds"] = ["Unknown option."];
                else
                    selections[questionId].Add(optionId);
            }

            if (question.Type == PracticeQuestionData.Single && selections[questionId].Count > 1)
                errors[$"answers[{index}].selectedOptionIds"] = ["This question has one answer."];
        }

        if (errors.Count > 0)
            return Failure<PracticeAttemptResponse>(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var answers = questions.Select(q =>
        {
            var selected = selections.GetValueOrDefault(q.Id) ?? [];
            var correct = selected.Count > 0 && selected.SetEquals(q.Options.Where(o => o.IsCorrect).Select(o => o.Id));
            return new PracticeAnswerData(q.Id, selected.ToList(), correct);
        }).ToList();
        var correctCount = answers.Count(a => a.Correct);
        var attempt = new PracticeAttempt
        {
            PracticeExamId = exam.Id,
            OwnerId = exam.OwnerId,
            SubmittedAt = clock.UtcNow,
            CorrectCount = correctCount,
            QuestionCount = questions.Count,
            Percent = questions.Count == 0 ? 0 : Math.Round(100m * correctCount / questions.Count, 2),
            AnswersJson = JsonSerializer.Serialize(answers, Json),
        };
        db.PracticeAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        return Result<PracticeAttemptResponse>.Success(Result(attempt, questions, answers));
    }

    // GET /api/practice/exams/{id}/attempts
    public async Task<Result<IReadOnlyList<PracticeAttemptSummary>>> ListAttemptsAsync(string examId, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam)
            return Failure<IReadOnlyList<PracticeAttemptSummary>>(PracticeExamNotFound());
        var attempts = await db.PracticeAttempts.AsNoTracking().Where(a => a.PracticeExamId == exam.Id)
            .OrderByDescending(a => a.SubmittedAt).ThenBy(a => a.Id)
            .Select(a => new PracticeAttemptSummary(a.Id, a.SubmittedAt, a.CorrectCount, a.QuestionCount, a.Percent))
            .ToListAsync(ct);
        return Result<IReadOnlyList<PracticeAttemptSummary>>.Success(attempts);
    }

    // GET /api/practice/exams/{id}/attempts/{attemptId}
    public async Task<Result<PracticeAttemptResponse>> GetAttemptAsync(string examId, string attemptId, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam || !Guid.TryParse(attemptId, out var id)
            || await db.PracticeAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.PracticeExamId == exam.Id, ct) is not { } attempt)
            return Failure<PracticeAttemptResponse>(new AppError(ErrorCodes.AttemptNotFound, "The attempt was not found."));
        var answers = JsonSerializer.Deserialize<List<PracticeAnswerData>>(attempt.AnswersJson, Json) ?? [];
        return Result<PracticeAttemptResponse>.Success(Result(attempt, Questions(exam), answers));
    }

    // The caller's practice exams that are not deleted.
    private IQueryable<PracticeExam> Visible() =>
        db.PracticeExams.AsNoTracking().Where(e => e.OwnerId == currentUser.UserId && e.DeletedAt == null);

    private Task<PracticeExam?> OwnExamAsync(string examId, CancellationToken ct) =>
        Guid.TryParse(examId, out var id)
            ? Visible().SingleOrDefaultAsync(e => e.Id == id, ct)
            : Task.FromResult<PracticeExam?>(null);

    internal static List<PracticeQuestionData> Questions(PracticeExam exam) =>
        exam.QuestionsJson is null ? [] : JsonSerializer.Deserialize<List<PracticeQuestionData>>(exam.QuestionsJson, Json) ?? [];

    private static PracticeAttemptResponse Result(PracticeAttempt attempt, List<PracticeQuestionData> questions, List<PracticeAnswerData> answers) =>
        new(attempt.Id, attempt.PracticeExamId, attempt.SubmittedAt, attempt.CorrectCount, attempt.QuestionCount, attempt.Percent,
            questions.Select(q =>
            {
                var answer = answers.FirstOrDefault(a => a.QuestionId == q.Id);
                return new PracticeQuestionResult(q.Id, q.Position, q.Text, q.Type == PracticeQuestionData.Multi,
                    q.Options.Select(o => new PracticeOptionResult(o.Id, o.Text, o.IsCorrect)).ToList(),
                    answer?.SelectedOptionIds ?? [], answer?.Correct ?? false, q.Explanation);
            }).ToList());

    private static PracticeExamResponse Describe(PracticeExam exam, List<PracticeAttempt> attempts, bool withQuestions)
    {
        var latest = attempts.OrderByDescending(a => a.SubmittedAt).FirstOrDefault();
        return new PracticeExamResponse(
            exam.Id, exam.Title, exam.LectureSourceId, exam.Status.ToString(), exam.RequestedQuestionCount, exam.QuestionCount,
            exam.Difficulty, exam.Language, exam.AllowMultipleAnswers, exam.FailureCode, FailureMessage(exam.FailureCode),
            exam.CreatedAt, exam.CompletedAt, attempts.Count, attempts.Count == 0 ? null : attempts.Max(a => a.Percent), latest?.Percent)
        {
            Provider = exam.Provider,
            Model = exam.Model,
            Questions = withQuestions && exam.Status == PracticeExamStatus.Ready
                ? Questions(exam).Select(q => new PracticeQuestionView(q.Id, q.Position, q.Text, q.Type == PracticeQuestionData.Multi,
                    q.Options.Select(o => new PracticeOptionView(o.Id, o.Text)).ToList())).ToList()
                : null,
        };
    }

    private static string? FailureMessage(string? code) => code switch
    {
        null => null,
        PracticeGenerationException.SourceInsufficient => "The lecture does not have enough content to write questions.",
        PracticeGenerationException.SourceTooLong => "The lecture is too long for the question generator.",
        PracticeGenerationService.SourceDeleted => "The lecture was deleted before the questions were written.",
        PracticeGenerationService.NoValidQuestions => "The generator did not return usable questions. Try again.",
        PracticeGenerationService.Interrupted => "Generation was interrupted. Try again.",
        _ => "The question generator is not available. Try again later.",
    };

    private static LectureResponse Describe(LectureSource l) =>
        new(l.Id, l.Title, l.FileName, l.FileType, l.SizeBytes, l.TextLength, l.Truncated, l.UploadedAt);

    // Collapses runs of spaces and blank lines and removes control characters, so the length limits count content.
    internal static string Normalize(string text)
    {
        var result = new StringBuilder(Math.Min(text.Length, 1 << 20));
        var blankLines = 0;
        foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var words = rawLine.Split([' ', '\t', ' ', '\f', '\v'], StringSplitOptions.RemoveEmptyEntries);
            var line = new string(string.Join(' ', words).Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (line.Length == 0)
            {
                blankLines++;
                continue;
            }

            if (result.Length > 0)
                result.Append(blankLines > 0 ? "\n\n" : "\n");
            result.Append(line);
            blankLines = 0;
        }

        return result.ToString();
    }

    private static string TitleFrom(string? fileName)
    {
        var name = Path.GetFileNameWithoutExtension(SafeFileName(fileName, string.Empty)).Trim();
        if (name.Length == 0)
            return "Lecture";
        return name.Length > LectureSource.TitleMaxLength ? name[..LectureSource.TitleMaxLength] : name;
    }

    // The file name for display: no path, no control characters, at most 255 characters, with the detected extension.
    private static string SafeFileName(string? fileName, string fileType)
    {
        var name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (fileType.Length > 0 && !name.EndsWith("." + fileType, StringComparison.OrdinalIgnoreCase))
            name = (name.Length == 0 ? "lecture" : name) + "." + fileType;
        return name.Length > LectureSource.FileNameMaxLength ? name[^LectureSource.FileNameMaxLength..] : name;
    }

    private static AppError Field(string field, string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });

    private static AppError LectureNotFound() => new(ErrorCodes.LectureNotFound, "The lecture was not found.");

    private static AppError PracticeExamNotFound() => new(ErrorCodes.PracticeExamNotFound, "The practice exam was not found.");

    private static Result<T> Failure<T>(AppError error) => Result<T>.Failure(error);
}
