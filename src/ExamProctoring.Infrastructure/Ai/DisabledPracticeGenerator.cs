using ExamProctoring.Application.Practice;

namespace ExamProctoring.Infrastructure.Ai;

// PracticeGeneration:Provider = Disabled (the default): practice exams cannot be generated, nothing is ever invented.
public sealed class DisabledPracticeGenerator : IPracticeQuestionGenerator
{
    public bool IsEnabled => false;

    public string Provider => "Disabled";

    public Task<GeneratedQuestionSet> GenerateAsync(PracticeGenerationRequest request, CancellationToken ct) =>
        throw new PracticeGenerationException(PracticeGenerationException.ProviderUnavailable, "Practice generation is not configured.");
}
