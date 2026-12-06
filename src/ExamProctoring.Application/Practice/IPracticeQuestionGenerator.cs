namespace ExamProctoring.Application.Practice;

// Writes multiple-choice questions from lecture text (Sprint 3 AI self-assessment, docs/AI_SERVICE_CONTRACT.md §5).
// Implementations: Disabled (default), AiService (the AI team's service) and Anthropic (alternative). The provider is
// chosen by PracticeGeneration:Provider and is never switched automatically: the alternative costs money per call.
// Whatever comes back is checked by PracticeQuestionRules before anything is stored or shown.
public interface IPracticeQuestionGenerator
{
    bool IsEnabled { get; }

    // "Disabled", "AiService" or "Anthropic".
    string Provider { get; }

    Task<GeneratedQuestionSet> GenerateAsync(PracticeGenerationRequest request, CancellationToken ct);
}

public sealed record PracticeGenerationRequest(
    string Title,
    string Text,
    string Language,
    int QuestionCount,
    string Difficulty,
    int OptionsPerQuestion,
    bool AllowMultipleAnswers)
{
    public override string ToString() => $"PracticeGenerationRequest {{ QuestionCount = {QuestionCount}, TextLength = {Text.Length} }}";
}

public sealed record GeneratedQuestionSet(string? Model, IReadOnlyList<GeneratedQuestion> Questions);

// Type: mcq_single or mcq_multi.
public sealed record GeneratedQuestion(string? Type, string? Text, IReadOnlyList<GeneratedOption>? Options, string? Explanation, string? Difficulty);

public sealed record GeneratedOption(string? Text, bool? IsCorrect);

// The generator could not produce questions. Code: source_insufficient (not enough content), source_too_long,
// provider_unavailable (timeout, error, rate limit, refusal, or an answer outside the contract).
public sealed class PracticeGenerationException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public const string SourceInsufficient = "source_insufficient";
    public const string SourceTooLong = "source_too_long";
    public const string ProviderUnavailable = "provider_unavailable";

    public string Code { get; } = code;
}
