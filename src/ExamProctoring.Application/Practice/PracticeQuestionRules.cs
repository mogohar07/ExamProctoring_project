namespace ExamProctoring.Application.Practice;

// The checks every generated question must pass before it is stored (docs/AI_SERVICE_CONTRACT.md §5). Invalid questions
// are dropped, never shown or repaired.
public static class PracticeQuestionRules
{
    public const int MinCount = 1;
    public const int MinOptions = 2;
    public const int MaxOptions = 6;
    public const int TextMaxLength = 2000;
    public const int OptionMaxLength = 500;
    public const int ExplanationMaxLength = 2000;

    // The valid questions, numbered from 1, at most `limit` of them.
    public static List<PracticeQuestionData> Accept(IEnumerable<GeneratedQuestion> questions, bool allowMultiple, int limit)
    {
        var accepted = new List<PracticeQuestionData>();
        var seenTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var question in questions)
        {
            if (accepted.Count >= limit)
                break;
            if (Check(question, allowMultiple) is not { } valid || !seenTexts.Add(valid.Text))
                continue;
            accepted.Add(valid with { Position = accepted.Count + 1 });
        }

        return accepted;
    }

    // The question in stored form, or null when it breaks a rule.
    public static PracticeQuestionData? Check(GeneratedQuestion? question, bool allowMultiple)
    {
        if (question is null || question.Type is not (PracticeQuestionData.Single or PracticeQuestionData.Multi))
            return null;
        if (question.Type == PracticeQuestionData.Multi && !allowMultiple)
            return null;
        var text = Clean(question.Text);
        if (text is null || text.Length > TextMaxLength)
            return null;
        if (question.Options is not { Count: >= MinOptions and <= MaxOptions } options)
            return null;

        var cleaned = new List<PracticeOptionData>();
        var optionTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in options)
        {
            var optionText = Clean(option?.Text);
            if (option?.IsCorrect is not { } isCorrect || optionText is null || optionText.Length > OptionMaxLength || !optionTexts.Add(optionText))
                return null;
            cleaned.Add(new PracticeOptionData(Guid.NewGuid(), optionText, isCorrect));
        }

        var correct = cleaned.Count(o => o.IsCorrect);
        if (question.Type == PracticeQuestionData.Single ? correct != 1 : correct < 1 || correct == cleaned.Count)
            return null;

        var explanation = Clean(question.Explanation);
        if (explanation is { Length: > ExplanationMaxLength })
            return null;
        var difficulty = question.Difficulty is "easy" or "medium" or "hard" ? question.Difficulty : null;
        return new PracticeQuestionData(Guid.NewGuid(), 0, question.Type, text, cleaned, explanation, difficulty);
    }

    // Trimmed text without control characters (other than line breaks and tabs); null when empty.
    private static string? Clean(string? value)
    {
        if (value is null)
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            return null;
        return trimmed;
    }
}
