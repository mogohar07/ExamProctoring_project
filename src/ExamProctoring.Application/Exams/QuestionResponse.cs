using ExamProctoring.Domain.Exams;

namespace ExamProctoring.Application.Exams;

// A question as its owning instructor sees it (D35, S1): exactly these fields, including the correct option and the
// model answer. An Essay has no options. Marks is null when not set yet (Draft only).
public sealed record QuestionResponse(
    Guid Id,
    Guid ExamId,
    string Type,
    string Text,
    decimal? Marks,
    string? ModelAnswer,
    int Position,
    IReadOnlyList<QuestionOptionResponse> Options)
{
    // True for an MCQ with more than one correct option (students pick all that apply).
    public bool AllowsMultipleAnswers { get; init; }

    // Code questions only; null for Mcq and Essay.
    public IReadOnlyList<string>? Languages { get; init; }

    public string? DefaultLanguage { get; init; }

    public bool? AutoCompletionEnabled { get; init; }

    public string? StarterCode { get; init; }

    public int? TimeLimitSeconds { get; init; }

    // Every test, hidden ones included: this response is for the owning instructor only.
    public IReadOnlyList<CodeTestCaseResponse>? TestCases { get; init; }

    internal static QuestionResponse From(Question question, IEnumerable<QuestionOption> options, IEnumerable<CodeTestCase>? tests = null)
    {
        var optionList = options.ToList();
        var isCode = question.Type == QuestionType.Code;
        return Base(question, optionList) with
        {
            AllowsMultipleAnswers = question.Type == QuestionType.Mcq && QuestionRules.AllowsMultipleAnswers(optionList),
            Languages = isCode ? SplitLanguages(question.CodeLanguages) : null,
            DefaultLanguage = isCode ? question.DefaultLanguage : null,
            AutoCompletionEnabled = isCode ? question.AutoCompletionEnabled : null,
            StarterCode = isCode ? question.StarterCode : null,
            TimeLimitSeconds = isCode ? question.CodeTimeLimitSeconds : null,
            TestCases = isCode
                ? (tests ?? []).OrderBy(t => t.Position)
                    .Select(t => new CodeTestCaseResponse(t.Id, t.Input, t.ExpectedOutput, t.IsHidden, t.Weight, t.Position)).ToList()
                : null,
        };
    }

    internal static IReadOnlyList<string> SplitLanguages(string? languages) =>
        string.IsNullOrEmpty(languages) ? [] : languages.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static QuestionResponse Base(Question question, IEnumerable<QuestionOption> options) => new(
        question.Id,
        question.ExamId,
        question.Type.ToString(),
        question.Text,
        question.Marks,
        question.ModelAnswer,
        question.Position,
        options
            .OrderBy(option => option.Position)
            .Select(option => new QuestionOptionResponse(option.Id, option.Text, option.IsCorrect, option.Position))
            .ToList());
}

public sealed record CodeTestCaseResponse(Guid Id, string Input, string ExpectedOutput, bool IsHidden, int Weight, int Position);

public sealed record QuestionOptionResponse(Guid Id, string Text, bool IsCorrect, int Position);

// 200 body of GET /api/exams/{id}/questions (D35, S2): every question of the exam in position order, not paged.
public sealed record QuestionListResponse(IReadOnlyList<QuestionResponse> Items);
