namespace ExamProctoring.Infrastructure.Ai;

// "Ai" in configuration. Disabled by default. The API key is never in appsettings: use user secrets in development and
// an environment variable (Ai__Anthropic__ApiKey) in deployment. See docs/AI_INTEGRATION_SETUP.md.
public sealed class AiOptions
{
    public const string SectionName = "Ai";

    public AiProvider Provider { get; set; } = AiProvider.Disabled;

    public AnthropicOptions Anthropic { get; set; } = new();
}

public enum AiProvider
{
    Disabled,
    Anthropic,
}

public sealed class AnthropicOptions
{
    public string? ApiKey { get; set; }

    public string Model { get; set; } = "claude-opus-5-5";

    public int MaxTokens { get; set; } = 8000;

    public int TimeoutSeconds { get; set; } = 120;
}
