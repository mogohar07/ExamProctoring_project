using ExamProctoring.Application.CodeExecution;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Stands in for the external code-execution service (Judge0) in tests. Off unless a test turns it on. The "program"
// is a keyword: "sum" prints the sum of the integers on stdin, "echo" prints stdin, "compile-error" fails to compile,
// "loop" times out. Never runs anything.
public sealed class FakeCodeRunner : ICodeRunner
{
    public bool Enabled { get; set; }

    public int Runs { get; private set; }

    public bool IsEnabled => Enabled;

    public string Provider => "Fake";

    public Task<CodeRunResult> RunAsync(CodeRunRequest request, CancellationToken ct)
    {
        Runs++;
        if (request.Source.Contains("compile-error"))
            return Task.FromResult(new CodeRunResult(CodeRunOutcome.CompileError, null, null, "error: expected ';'", null, null));
        if (request.Source.Contains("loop"))
            return Task.FromResult(new CodeRunResult(CodeRunOutcome.TimeLimitExceeded, null, null, null, request.TimeLimitSeconds, null));
        var stdout = request.Source.Contains("sum")
            ? request.Stdin.Split(' ', '\n').Select(t => int.TryParse(t, out var n) ? n : 0).Sum() + "\n"
            : request.Stdin;
        return Task.FromResult(new CodeRunResult(CodeRunOutcome.Completed, stdout, string.Empty, null, 0.01m, 1024));
    }
}
