using ExamProctoring.Domain.Exams;

namespace ExamProctoring.Application.Exams;

// POST /api/exams/{id}/questions and PUT /api/questions/{id} (D31-D33): the complete question with all its options.
// An update replaces the whole question; options are stored in the order given. The exam, the position and the ids are
// never taken from the request.
public sealed record QuestionRequest(
    string? Type,
    string? Text,
    decimal? Marks,
    string? ModelAnswer,
    IReadOnlyList<QuestionOptionRequest?>? Options)
{
    public const int MaxTestCases = 50;
    public const int StarterCodeMaxLength = 20000;
    public const int MinTimeLimitSeconds = 1;
    public const int MaxTimeLimitSeconds = 20;

    // Code questions only (ignored for Mcq and Essay): the allowed languages (c, cpp, java, python, javascript), the
    // default language (one of them; the first when missing), editor auto-completion (true when missing), optional
    // starter code, the run time limit in seconds (default from configuration) and the tests.
    public IReadOnlyList<string?>? Languages { get; init; }

    public string? DefaultLanguage { get; init; }

    public bool? AutoCompletionEnabled { get; init; }

    public string? StarterCode { get; init; }

    public int? TimeLimitSeconds { get; init; }

    public IReadOnlyList<CodeTestCaseRequest?>? TestCases { get; init; }

    // The type, or null when the value is not one of the type names in any letter case (numbers are not accepted).
    internal static QuestionType? ParseType(string? value) =>
        Enum.GetValues<QuestionType>()
            .Where(type => string.Equals(type.ToString(), value, StringComparison.OrdinalIgnoreCase))
            .Select(type => (QuestionType?)type)
            .FirstOrDefault();
}

// One MCQ option. A missing IsCorrect means false.
public sealed record QuestionOptionRequest(string? Text, bool? IsCorrect);

// One test of a code question. A missing IsHidden means hidden; a missing Weight means 1.
public sealed record CodeTestCaseRequest(string? Input, string? ExpectedOutput, bool? IsHidden, int? Weight);

// PUT /api/exams/{examId}/questions/order.
public sealed record QuestionOrderRequest(IReadOnlyList<string?>? QuestionIds);
