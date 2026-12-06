using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using ExamProctoring.Application.CodeExecution;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.CodeExecution;

// No code-execution service configured: nothing runs. Callers check IsEnabled and answer honestly (503 / manual marking).
public sealed class DisabledCodeRunner : ICodeRunner
{
    public bool IsEnabled => false;

    public string Provider => "Disabled";

    public Task<CodeRunResult> RunAsync(CodeRunRequest request, CancellationToken ct) =>
        throw new CodeRunnerUnavailableException("No code-execution service is configured.");
}

// Judge0 (https://judge0.com, self-hosted): every run is a separate submission, compiled and run inside Judge0's
// isolate sandbox with CPU, wall-clock, memory and output limits. Source, input and output travel base64-encoded.
public sealed class Judge0CodeRunner(HttpClient http, IOptions<CodeExecutionOptions> options) : ICodeRunner
{
    private CodeExecutionOptions Options => options.Value;

    public bool IsEnabled => true;

    public string Provider => "Judge0";

    public async Task<CodeRunResult> RunAsync(CodeRunRequest request, CancellationToken ct)
    {
        if (!Options.Judge0.LanguageIds.TryGetValue(request.Language, out var languageId))
            throw new CodeRunnerUnavailableException($"No Judge0 language id is configured for '{request.Language}'.");

        var submission = new Submission(
            Encode(request.Source), languageId, Encode(request.Stdin),
            CpuTimeLimit: request.TimeLimitSeconds, WallTimeLimit: request.TimeLimitSeconds * 2 + 1,
            MemoryLimit: Options.MemoryLimitKb, MaxFileSize: Options.MaxOutputKb, EnableNetwork: false);

        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync("submissions?base64_encoded=true&wait=true", submission, ct);
        }
        catch (HttpRequestException exception)
        {
            throw new CodeRunnerUnavailableException("The code-execution service could not be reached.", exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new CodeRunnerUnavailableException($"The code-execution service answered {(int)response.StatusCode}.");
            var result = await response.Content.ReadFromJsonAsync<SubmissionResult>(ct)
                ?? throw new CodeRunnerUnavailableException("The code-execution service sent an empty answer.");
            return new CodeRunResult(MapStatus(result.Status?.Id ?? 13), Decode(result.Stdout), Decode(result.Stderr), Decode(result.CompileOutput),
                decimal.TryParse(result.Time, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var time) ? time : null,
                result.Memory);
        }
    }

    // https://ce.judge0.com/statuses: 3 Accepted, 4 Wrong Answer (we compare ourselves, no expected_output is sent),
    // 5 Time Limit Exceeded, 6 Compilation Error, 7-12 runtime errors, 13 Internal Error, 14 Exec Format Error.
    private static CodeRunOutcome MapStatus(int id) => id switch
    {
        3 or 4 => CodeRunOutcome.Completed,
        5 => CodeRunOutcome.TimeLimitExceeded,
        6 => CodeRunOutcome.CompileError,
        >= 7 and <= 12 => CodeRunOutcome.RuntimeError,
        _ => CodeRunOutcome.InternalError,
    };

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string? Decode(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
            return base64;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(base64.Replace("\n", string.Empty)));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private sealed record Submission(
        [property: JsonPropertyName("source_code")] string SourceCode,
        [property: JsonPropertyName("language_id")] int LanguageId,
        [property: JsonPropertyName("stdin")] string Stdin,
        [property: JsonPropertyName("cpu_time_limit")] double CpuTimeLimit,
        [property: JsonPropertyName("wall_time_limit")] double WallTimeLimit,
        [property: JsonPropertyName("memory_limit")] int MemoryLimit,
        [property: JsonPropertyName("max_file_size")] int MaxFileSize,
        [property: JsonPropertyName("enable_network")] bool EnableNetwork);

    private sealed record SubmissionResult(
        [property: JsonPropertyName("stdout")] string? Stdout,
        [property: JsonPropertyName("stderr")] string? Stderr,
        [property: JsonPropertyName("compile_output")] string? CompileOutput,
        [property: JsonPropertyName("time")] string? Time,
        [property: JsonPropertyName("memory")] int? Memory,
        [property: JsonPropertyName("status")] SubmissionStatus? Status);

    private sealed record SubmissionStatus([property: JsonPropertyName("id")] int Id, [property: JsonPropertyName("description")] string? Description);
}
