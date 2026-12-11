namespace ExamProctoring.Application.Proctoring;

// "Collusion" in configuration (FR-31). Environment variables: Collusion__ThresholdPercent, Collusion__MinWords,
// Collusion__ShingleSize.
public sealed class CollusionOptions
{
    public const string SectionName = "Collusion";

    // A pair of answers is reported when its similarity is at least this percentage (50-100).
    public int ThresholdPercent { get; set; } = 80;

    // Answers with fewer words are not compared (1-500): short answers are often alike by chance.
    public int MinWords { get; set; } = 15;

    // Words per shingle (1-10). 3 tolerates reordered sentences while still needing matching phrases.
    public int ShingleSize { get; set; } = 3;

    public bool IsValid() => ThresholdPercent is >= 50 and <= 100 && MinWords is >= 1 and <= 500 && ShingleSize is >= 1 and <= 10;
}
