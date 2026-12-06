namespace ExamProctoring.Application.CodeExecution;

// Runs one program on one input in an isolated sandbox OUTSIDE the API server (Infrastructure/CodeExecution: Judge0).
// The API never compiles or runs student code itself. When no service is configured, IsEnabled is false and nothing runs.
public interface ICodeRunner
{
    bool IsEnabled { get; }

    // "Disabled" or the service name ("Judge0").
    string Provider { get; }

    Task<CodeRunResult> RunAsync(CodeRunRequest request, CancellationToken ct);
}

public sealed record CodeRunRequest(string Language, string Source, string Stdin, int TimeLimitSeconds);

public enum CodeRunOutcome
{
    // The program ran and exited normally (its output still has to match).
    Completed,
    CompileError,
    RuntimeError,
    TimeLimitExceeded,
    MemoryLimitExceeded,
    // The sandbox could not run the program (service error). Not the student's fault.
    InternalError,
}

public sealed record CodeRunResult(CodeRunOutcome Outcome, string? Stdout, string? Stderr, string? CompileOutput, decimal? TimeSeconds, int? MemoryKb);

// Thrown when the code-execution service cannot be reached or answers with an error.
public sealed class CodeRunnerUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
