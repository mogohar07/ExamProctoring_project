namespace ExamProctoring.Infrastructure.CodeExecution;

// "CodeExecution" in configuration. Disabled by default: no student code runs anywhere until a separate code-execution
// service is set up (docs/CODE_EXECUTION_SETUP.md). The API never runs student code itself.
public sealed class CodeExecutionOptions
{
    public const string SectionName = "CodeExecution";

    // Disabled or Judge0.
    public CodeExecutionProvider Provider { get; set; } = CodeExecutionProvider.Disabled;

    public Judge0Options Judge0 { get; set; } = new();

    // Per run, in the sandbox.
    public int MemoryLimitKb { get; set; } = 262144;

    // Programs printing more than this are cut (and fail the comparison).
    public int MaxOutputKb { get; set; } = 64;

    // Background grading: how many answers per pass.
    public int GradingBatchSize { get; set; } = 20;
}

public enum CodeExecutionProvider
{
    Disabled,
    Judge0,
}

public sealed class Judge0Options
{
    // For example http://judge0:2358 (the Judge0 server, on a private network, never on the API machine's public side).
    public string BaseUrl { get; set; } = string.Empty;

    // Judge0's AUTHN_HEADER / AUTHN_TOKEN, when the server requires one. Keep the token in user secrets or environment.
    public string AuthHeader { get; set; } = "X-Auth-Token";

    public string? AuthToken { get; set; }

    // Judge0 language ids for the Examora language ids. Defaults match Judge0 CE 1.13.
    public Dictionary<string, int> LanguageIds { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c"] = 50,
        ["cpp"] = 54,
        ["java"] = 62,
        ["python"] = 71,
        ["javascript"] = 63,
    };

    public int RequestTimeoutSeconds { get; set; } = 60;
}
