using ExamProctoring.Application.Practice;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Ai;

// PracticeGeneration:Provider needs its provider's settings: AiService the service address and key, Anthropic the
// Ai:Anthropic key. Checked when the API starts. The provider is never changed here or anywhere else automatically.
public sealed class PracticeGenerationProviderValidator(IOptions<AiServiceOptions> aiService, IOptions<AiOptions> ai) : IValidateOptions<PracticeOptions>
{
    public ValidateOptionsResult Validate(string? name, PracticeOptions options)
    {
        var problems = new List<string>();
        if (options.MaxPdfPages is < 1 or > 2000 || options.MaxSourceCharacters is < 1000 or > 60_000
            || options.MinSourceCharacters < 1 || options.MinSourceCharacters >= options.MaxSourceCharacters
            || options.MaxLecturesPerStudent is < 1 or > 1000 || options.MaxGenerationsPerDay is < 1 or > 1000
            || options.MaxQuestionCount is < 1 or > 30 || options.AnthropicTimeoutSeconds is < 30 or > 900
            || options.AnthropicMaxTokens is < 1024 or > 64_000)
            problems.Add("PracticeGeneration limits are out of range (MaxSourceCharacters at most 60000 and MaxQuestionCount at most 30, as in the AI service contract).");

        // Longer than the slowest provider call, so a running generation is never taken for an interrupted one.
        var slowestCallMinutes = Math.Max(2 * aiService.Value.GenerationTimeoutSeconds + 1, options.AnthropicTimeoutSeconds) / 60.0;
        if (options.StaleGenerationMinutes <= slowestCallMinutes || options.StaleGenerationMinutes > 24 * 60)
            problems.Add($"PracticeGeneration:StaleGenerationMinutes must be longer than the slowest provider call ({slowestCallMinutes:0.#} minutes) and at most 1440.");

        if (options.Provider == PracticeProvider.AiService)
        {
            if (!aiService.Value.HasValidBaseUrl())
                problems.Add("AiService:BaseUrl must be an absolute http(s) URL when PracticeGeneration:Provider is AiService.");
            if (string.IsNullOrWhiteSpace(aiService.Value.ApiKey))
                problems.Add("AiService:ApiKey is required when PracticeGeneration:Provider is AiService (user secrets or the AiService__ApiKey environment variable).");
        }

        if (options.Provider == PracticeProvider.Anthropic && string.IsNullOrWhiteSpace(ai.Value.Anthropic.ApiKey))
            problems.Add("Ai:Anthropic:ApiKey is required when PracticeGeneration:Provider is Anthropic (user secrets or the Ai__Anthropic__ApiKey environment variable).");

        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}
