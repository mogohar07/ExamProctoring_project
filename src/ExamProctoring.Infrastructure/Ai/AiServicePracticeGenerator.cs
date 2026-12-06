using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ExamProctoring.Application.Practice;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Ai;

// PracticeGeneration:Provider = AiService. Calls POST /v1/practice/questions of the AI team's service
// (docs/AI_SERVICE_CONTRACT.md §1 and §5) with the extracted lecture text. Retries once after 1 s on a connection failure
// or 503 (§1). The response must echo the requestId and have the contract's shape; each question is then checked by
// PracticeQuestionRules (invalid ones are dropped). 413 source_too_long and 422 source_insufficient are reported as such;
// any other failure is provider_unavailable. Lecture text, questions and the API key are never logged.
public sealed partial class AiServicePracticeGenerator(
    HttpClient http, IOptions<AiServiceOptions> options, ILogger<AiServicePracticeGenerator> logger) : IPracticeQuestionGenerator
{
    public const string Path = "v1/practice/questions";
    public const int MaxQuestionsInResponse = 100;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
    };

    public bool IsEnabled => true;

    public string Provider => "AiService";

    public async Task<GeneratedQuestionSet> GenerateAsync(PracticeGenerationRequest request, CancellationToken ct)
    {
        var requestId = Guid.NewGuid().ToString();
        var body = new
        {
            requestId,
            language = request.Language,
            source = new { title = request.Title, text = request.Text },
            options = new
            {
                questionCount = request.QuestionCount,
                questionTypes = request.AllowMultipleAnswers ? new[] { "mcq_single", "mcq_multi" } : ["mcq_single"],
                difficulty = request.Difficulty,
                optionsPerQuestion = request.OptionsPerQuestion,
            },
        };

        for (var attempt = 1; ; attempt++)
        {
            var (response, retry) = await SendAsync(body, requestId, ct);
            if (response is not null)
                return response;
            if (!retry || attempt == 2)
                throw Unavailable("no usable answer");
            await Task.Delay(RetryDelay, ct);
        }
    }

    // The parsed answer, or null with whether one retry is allowed (connection failure or 503).
    private async Task<(GeneratedQuestionSet? Result, bool Retry)> SendAsync(object body, string requestId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = JsonContent.Create(body, options: Json) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("The AI service did not answer {Path} in time, request {RequestId}.", Path, requestId);
            return (null, false);
        }
        catch (HttpRequestException)
        {
            logger.LogWarning("The AI service could not be reached for {Path}, request {RequestId}.", Path, requestId);
            return (null, true);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var code = await ErrorCodeAsync(response, ct);
                logger.LogWarning("The AI service answered {Path} with {Status} ({Code}), request {RequestId}.", Path, (int)response.StatusCode, code, requestId);
                return response.StatusCode switch
                {
                    HttpStatusCode.RequestEntityTooLarge => throw new PracticeGenerationException(PracticeGenerationException.SourceTooLong, "The lecture is too long for the AI service."),
                    HttpStatusCode.UnprocessableEntity when code == PracticeGenerationException.SourceInsufficient =>
                        throw new PracticeGenerationException(PracticeGenerationException.SourceInsufficient, "The lecture does not have enough content."),
                    HttpStatusCode.ServiceUnavailable => (null, true),
                    _ => (null, false),
                };
            }

            QuestionsResponse? parsed;
            try
            {
                parsed = await response.Content.ReadFromJsonAsync<QuestionsResponse>(Json, ct);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                logger.LogWarning("The AI service answered {Path} outside the contract (not valid JSON), request {RequestId}.", Path, requestId);
                return (null, false);
            }

            if (parsed?.RequestId != requestId || parsed.Questions is not { } questions || questions.Count > MaxQuestionsInResponse)
            {
                logger.LogWarning("The AI service answered {Path} outside the contract (requestId or questions), request {RequestId}.", Path, requestId);
                return (null, false);
            }

            var model = parsed.Model is { Length: > 100 } ? parsed.Model[..100] : parsed.Model;
            // A null question is dropped; a null option makes its question invalid (PracticeQuestionRules).
            return (new GeneratedQuestionSet(model, questions.OfType<QuestionPart>().Select(q => new GeneratedQuestion(
                q.Type, q.Text, q.Options?.Select(o => new GeneratedOption(o?.Text, o?.IsCorrect)).ToList(), q.Explanation, q.Difficulty)).ToList()), false);
        }
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorBody>(Json, ct);
            return error?.Code is { } code && ErrorCode().IsMatch(code) ? code : "no code";
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return "no code";
        }
    }

    private static PracticeGenerationException Unavailable(string reason) =>
        new(PracticeGenerationException.ProviderUnavailable, $"The AI service is not available ({reason}).");

    [GeneratedRegex("^[a-z_]{1,40}$")]
    private static partial Regex ErrorCode();

    private sealed record QuestionsResponse(string? RequestId, string? Model, List<QuestionPart?>? Questions);

    private sealed record QuestionPart(string? Type, string? Text, List<OptionPart?>? Options, string? Explanation, string? Difficulty);

    private sealed record OptionPart(string? Text, bool? IsCorrect);

    private sealed record ErrorBody(string? Code);
}
