using ExamProctoring.Domain.Exams;

namespace ExamProctoring.Application.CodeExecution;

// Runs a code answer against test cases and compares outputs.
public sealed class CodeEvaluator(ICodeRunner runner)
{
    // Shown output is cut to this many characters (the full output is never stored).
    public const int MaxShownOutput = 4000;

    public bool IsEnabled => runner.IsEnabled;

    public string Provider => runner.Provider;

    public async Task<IReadOnlyList<TestRun>> RunAsync(string language, string code, IReadOnlyList<CodeTestCase> tests, int timeLimitSeconds, CancellationToken ct)
    {
        var results = new List<TestRun>();
        foreach (var test in tests)
        {
            var result = await runner.RunAsync(new CodeRunRequest(language, code, test.Input, timeLimitSeconds), ct);
            var passed = result.Outcome == CodeRunOutcome.Completed && OutputsMatch(result.Stdout, test.ExpectedOutput);
            results.Add(new TestRun(test, result, passed));
            // A compile error fails every test the same way: no need to send the rest.
            if (result.Outcome == CodeRunOutcome.CompileError)
            {
                results.AddRange(tests.Skip(results.Count).Select(t => new TestRun(t, result, false)));
                break;
            }
        }

        return results;
    }

    // Trailing whitespace on each line and trailing blank lines are ignored; everything else must match exactly.
    public static bool OutputsMatch(string? actual, string expected) => Normalize(actual ?? string.Empty) == Normalize(expected);

    public static string? Shorten(string? text) => text is { Length: > MaxShownOutput } ? text[..MaxShownOutput] + "\n…" : text;

    private static string Normalize(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(line => line.TrimEnd())).TrimEnd('\n');

    public sealed record TestRun(CodeTestCase Test, CodeRunResult Result, bool Passed);
}
