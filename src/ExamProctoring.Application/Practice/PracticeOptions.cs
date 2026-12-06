namespace ExamProctoring.Application.Practice;

// "PracticeGeneration" in configuration. Disabled by default: students can upload lectures but cannot generate.
// The provider is never switched automatically; Anthropic costs money per call and is chosen only by a person.
public sealed class PracticeOptions
{
    public const string SectionName = "PracticeGeneration";

    // Lecture files: at most 10 MB (fixed, because the request size limit of the upload endpoint is a constant).
    public const long MaxLectureBytes = 10 * 1024 * 1024;

    public PracticeProvider Provider { get; set; } = PracticeProvider.Disabled;

    public int MaxPdfPages { get; set; } = 300;

    // Text sent to the generator (contract §5: at most 60,000 characters); a longer lecture keeps its beginning.
    public int MaxSourceCharacters { get; set; } = 60_000;

    // Less text than this is refused at upload (for example a scanned PDF without a text layer).
    public int MinSourceCharacters { get; set; } = 300;

    public int MaxLecturesPerStudent { get; set; } = 50;

    // Generations a student may request per rolling 24 hours (each is a call to the AI provider).
    public int MaxGenerationsPerDay { get; set; } = 10;

    public int MaxQuestionCount { get; set; } = 30;

    // A generation still marked Generating after this long (the API stopped meanwhile) is marked Failed (interrupted).
    // Longer than the slowest provider call (AiService: 2 x 120 s with one retry; Anthropic: AnthropicTimeoutSeconds).
    public int StaleGenerationMinutes { get; set; } = 15;

    // Anthropic only: the whole streamed call, and the output budget (thinking and questions).
    public int AnthropicTimeoutSeconds { get; set; } = 300;

    public int AnthropicMaxTokens { get; set; } = 32_000;
}

public enum PracticeProvider
{
    Disabled,
    AiService,
    Anthropic,
}
