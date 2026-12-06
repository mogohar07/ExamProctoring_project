namespace ExamProctoring.Application.Practice;

// GET/POST /api/practice/lectures. The extracted text is not returned (the student has the file).
public sealed record LectureResponse(
    Guid Id,
    string Title,
    string FileName,
    string FileType,
    long SizeBytes,
    int TextLength,
    bool Truncated,
    DateTimeOffset UploadedAt);

// POST /api/practice/exams. Missing values take the defaults: 10 questions, mixed difficulty, English, 4 options, single
// answer only.
public sealed record CreatePracticeExamRequest(
    string? LectureId,
    int? QuestionCount,
    string? Difficulty,
    string? Language,
    int? OptionsPerQuestion,
    bool? AllowMultipleAnswers,
    string? Title)
{
    public static readonly string[] Difficulties = ["easy", "medium", "hard", "mixed"];
    public static readonly string[] Languages = ["en", "ar"];
}

// A practice exam. Status: Pending, Generating, Ready or Failed (FailureCode and FailureMessage say why). QuestionCount can
// be lower than RequestedQuestionCount when some generated questions failed the checks. Questions are present only on
// GET /api/practice/exams/{id} when Ready, and never carry the correct options (those come with an attempt's result).
public sealed record PracticeExamResponse(
    Guid Id,
    string Title,
    Guid? LectureId,
    string Status,
    int RequestedQuestionCount,
    int QuestionCount,
    string Difficulty,
    string Language,
    bool AllowMultipleAnswers,
    string? FailureCode,
    string? FailureMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    int Attempts,
    decimal? BestPercent,
    decimal? LatestPercent)
{
    public IReadOnlyList<PracticeQuestionView>? Questions { get; init; }

    // Who generated the questions (AiService or Anthropic) and the model, shown so the student knows they come from AI.
    public string? Provider { get; init; }

    public string? Model { get; init; }
}

public sealed record PracticeQuestionView(Guid Id, int Position, string Text, bool AllowsMultipleAnswers, IReadOnlyList<PracticeOptionView> Options);

public sealed record PracticeOptionView(Guid Id, string Text);

public sealed record PracticeExamListResponse(IReadOnlyList<PracticeExamResponse> Items, int Page, int PageSize, int TotalCount);

// POST /api/practice/exams/{id}/attempts. Unanswered questions count as wrong.
public sealed record PracticeSubmissionRequest(IReadOnlyList<PracticeAnswerRequest>? Answers);

public sealed record PracticeAnswerRequest(string? QuestionId, IReadOnlyList<string?>? SelectedOptionIds);

// GET /api/practice/exams/{id}/attempts: the history of one practice exam, newest first.
public sealed record PracticeAttemptSummary(Guid Id, DateTimeOffset SubmittedAt, int CorrectCount, int QuestionCount, decimal Percent);

// The graded attempt: after submitting, the student sees the correct options and the explanation of every question.
public sealed record PracticeAttemptResponse(
    Guid Id,
    Guid PracticeExamId,
    DateTimeOffset SubmittedAt,
    int CorrectCount,
    int QuestionCount,
    decimal Percent,
    IReadOnlyList<PracticeQuestionResult> Questions);

public sealed record PracticeQuestionResult(
    Guid QuestionId,
    int Position,
    string Text,
    bool AllowsMultipleAnswers,
    IReadOnlyList<PracticeOptionResult> Options,
    IReadOnlyList<Guid> SelectedOptionIds,
    bool Correct,
    string? Explanation);

public sealed record PracticeOptionResult(Guid Id, string Text, bool IsCorrect);

// Stored form of a generated question (PracticeExam.QuestionsJson).
public sealed record PracticeQuestionData(Guid Id, int Position, string Type, string Text, IReadOnlyList<PracticeOptionData> Options, string? Explanation, string? Difficulty)
{
    public const string Single = "mcq_single";
    public const string Multi = "mcq_multi";
}

public sealed record PracticeOptionData(Guid Id, string Text, bool IsCorrect);

// Stored form of an attempt's answers (PracticeAttempt.AnswersJson).
public sealed record PracticeAnswerData(Guid QuestionId, IReadOnlyList<Guid> SelectedOptionIds, bool Correct);
