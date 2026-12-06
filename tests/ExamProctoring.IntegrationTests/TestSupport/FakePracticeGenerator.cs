using ExamProctoring.Application.Practice;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Stands in for the practice question generator (the AI team's service or Anthropic) in tests. Off unless a test turns it
// on. The outcome is chosen by a marker in the lecture text: [INSUFFICIENT], [TOOLONG], [DOWN] (the provider fails),
// [INVALID] (only questions that break the rules), [MIXED] (two invalid questions among valid ones), [CRASH] (an
// unexpected exception). Otherwise it returns the requested number of valid questions: question n has n-th correct option
// "Right n" and, when multiple answers are allowed, every third question is mcq_multi with two correct options.
public sealed class FakePracticeGenerator : IPracticeQuestionGenerator
{
    public bool Enabled { get; set; }

    public bool IsEnabled => Enabled;

    public string Provider => "AiService";

    public List<PracticeGenerationRequest> Requests { get; } = [];

    public Task<GeneratedQuestionSet> GenerateAsync(PracticeGenerationRequest request, CancellationToken ct)
    {
        lock (Requests)
            Requests.Add(request);
        if (request.Text.Contains("[INSUFFICIENT]"))
            throw new PracticeGenerationException(PracticeGenerationException.SourceInsufficient, "not enough content");
        if (request.Text.Contains("[TOOLONG]"))
            throw new PracticeGenerationException(PracticeGenerationException.SourceTooLong, "too long");
        if (request.Text.Contains("[DOWN]"))
            throw new PracticeGenerationException(PracticeGenerationException.ProviderUnavailable, "down");
        if (request.Text.Contains("[CRASH]"))
            throw new InvalidOperationException("unexpected");

        var questions = new List<GeneratedQuestion>();
        if (request.Text.Contains("[INVALID]") || request.Text.Contains("[MIXED]"))
        {
            // Two correct options in a single-answer question, and a question with one option.
            questions.Add(new GeneratedQuestion("mcq_single", "Broken 1?", [new("A", true), new("B", true)], null, "easy"));
            questions.Add(new GeneratedQuestion("mcq_single", "Broken 2?", [new("A", true)], null, "easy"));
        }

        if (!request.Text.Contains("[INVALID]"))
        {
            for (var n = 1; n <= request.QuestionCount; n++)
            {
                var multi = request.AllowMultipleAnswers && n % 3 == 0;
                var options = new List<GeneratedOption> { new($"Right {n}", true), new($"Wrong {n}a", false), new($"Wrong {n}b", false) };
                if (multi)
                    options.Add(new GeneratedOption($"Also right {n}", true));
                questions.Add(new GeneratedQuestion(multi ? "mcq_multi" : "mcq_single", $"Question {n} about {request.Title}?", options,
                    $"Because of section {n}.", "medium"));
            }
        }

        return Task.FromResult(new GeneratedQuestionSet("fake-model-1", questions));
    }
}
