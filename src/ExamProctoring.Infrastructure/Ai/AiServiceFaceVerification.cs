using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ExamProctoring.Application.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Ai;

// FaceVerification:Provider = AiService. Calls POST /v1/faces/analyze and /v1/faces/verify of the AI team's service as
// specified in docs/AI_SERVICE_CONTRACT.md §1, §3 and §4.
//
// The response is checked strictly before anything is trusted: the echoed requestId, the types, the ranges, the problem
// codes, and that the decision agrees with its parts (verified only with one face, a match and a live face; a match only
// when the distance is within the threshold; live only when the score reaches the threshold). Any failure (timeout,
// connection error, a non-2xx status, or a response outside the contract) throws FaceServiceUnavailableException, so it
// can never be read as a pass. Images, base64 data and the API key are never logged.
public sealed partial class AiServiceFaceVerification(HttpClient http, IOptions<AiServiceOptions> options, ILogger<AiServiceFaceVerification> logger)
    : IFaceVerificationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
    };

    public bool IsEnabled => true;

    public string Provider => "AiService";

    public async Task<FaceAnalysis> AnalyzeAsync(FaceImage image, CancellationToken ct, bool fromDocument = false)
    {
        var requestId = Guid.NewGuid().ToString();
        var response = await PostAsync<AnalyzeResponse>("v1/faces/analyze", new
        {
            requestId,
            image = Image(image),
            checks = fromDocument ? new[] { "face", "quality" } : new[] { "face", "quality", "liveness" },
        }, requestId, ct);

        var problems = Problems(response.Problems);
        if (response.Accepted is not { } accepted || response.FaceCount is not { } faceCount || faceCount is < 0 or > 100)
            throw Invalid("analyze: accepted and faceCount are required");
        var liveness = Liveness(response.Liveness);
        var quality = response.Face?.QualityScore;
        if (quality is not null and (< 0 or > 1))
            throw Invalid("analyze: qualityScore out of range");
        if (accepted && (faceCount != 1 || problems.Count > 0 || (!fromDocument && liveness is not { IsLive: true })))
            throw Invalid("analyze: accepted disagrees with faceCount, problems or liveness");

        return new FaceAnalysis(accepted, faceCount, problems, quality, liveness?.Score, liveness?.Threshold, liveness?.Model);
    }

    public async Task<FaceComparison> VerifyAsync(FaceImage reference, FaceImage probe, CancellationToken ct)
    {
        var requestId = Guid.NewGuid().ToString();
        var response = await PostAsync<VerifyResponse>("v1/faces/verify", new
        {
            requestId,
            reference = Image(reference),
            probe = Image(probe),
            checks = new[] { "match", "liveness" },
        }, requestId, ct);

        var problems = Problems(response.Problems);
        if (response.Verified is not { } verified || response.FaceCount is not { } faceCount || faceCount is < 0 or > 100)
            throw Invalid("verify: verified and faceCount are required");
        var liveness = Liveness(response.Liveness);
        var match = response.Match;
        if (match is not null)
        {
            if (match.IsMatch is not { } isMatch || match.Distance is not { } distance || match.Threshold is not { } threshold
                || distance is < 0 or > 2 || threshold is <= 0 or > 2)
                throw Invalid("verify: match needs isMatch, distance (0-2) and threshold (0-2)");
            if (isMatch != (distance <= threshold))
                throw Invalid("verify: isMatch disagrees with distance and threshold");
        }

        if (verified && (faceCount != 1 || problems.Count > 0 || match is not { IsMatch: true } || liveness is not { IsLive: true }))
            throw Invalid("verify: verified disagrees with faceCount, problems, match or liveness");

        return new FaceComparison(verified, faceCount, problems, match?.Distance, match?.Threshold, Limit(match?.Model),
            liveness?.Score, liveness?.Threshold);
    }

    private async Task<T> PostAsync<T>(string path, object body, string requestId, CancellationToken ct) where T : ContractResponse
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FaceServiceUnavailableException("timeout");
        }
        catch (HttpRequestException exception)
        {
            throw new FaceServiceUnavailableException("connection failed", exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var code = await ErrorCodeAsync(response, ct);
                logger.LogWarning("The AI service answered {Path} with {Status} ({Code}), request {RequestId}.", path, (int)response.StatusCode, code, requestId);
                throw new FaceServiceUnavailableException($"status {(int)response.StatusCode}");
            }

            T? parsed;
            try
            {
                parsed = await response.Content.ReadFromJsonAsync<T>(Json, ct);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                throw Invalid("response is not valid JSON for the contract", exception);
            }

            if (parsed is null || parsed.RequestId != requestId)
                throw Invalid("requestId missing or different");
            return parsed;
        }
    }

    private static object Image(FaceImage image) => new { contentType = image.ContentType, data = Convert.ToBase64String(image.Content) };

    private static IReadOnlyList<string> Problems(List<string>? problems)
    {
        if (problems is null || problems.Count > 10 || problems.Any(p => p is null || !ProblemCode().IsMatch(p)))
            throw Invalid("problems must be a list of at most 10 lowercase codes");
        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    private static LivenessPart? Liveness(LivenessPart? liveness)
    {
        if (liveness is null)
            return null;
        if (liveness.IsLive is not { } isLive || liveness.Score is not { } score || liveness.Threshold is not { } threshold
            || score is < 0 or > 1 || threshold is <= 0 or > 1)
            throw Invalid("liveness needs isLive, score (0-1) and threshold (0-1)");
        if (isLive != (score >= threshold))
            throw Invalid("liveness isLive disagrees with score and threshold");
        return liveness with { Model = Limit(liveness.Model) };
    }

    private static string? Limit(string? value) => value is { Length: > 100 } ? value[..100] : value;

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorBody>(Json, ct);
            return error?.Code is { } code && ProblemCode().IsMatch(code) ? code : "no code";
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return "no code";
        }
    }

    private static FaceServiceUnavailableException Invalid(string reason, Exception? inner = null) => new($"invalid response: {reason}", inner);

    [GeneratedRegex("^[a-z_]{1,40}$")]
    private static partial Regex ProblemCode();

    private abstract record ContractResponse
    {
        public string? RequestId { get; init; }

        public int? FaceCount { get; init; }

        public List<string>? Problems { get; init; }

        public LivenessPart? Liveness { get; init; }
    }

    private sealed record AnalyzeResponse : ContractResponse
    {
        public FacePart? Face { get; init; }

        public bool? Accepted { get; init; }
    }

    private sealed record VerifyResponse : ContractResponse
    {
        public MatchPart? Match { get; init; }

        public bool? Verified { get; init; }
    }

    private sealed record FacePart(decimal? QualityScore);

    private sealed record LivenessPart(bool? IsLive, decimal? Score, decimal? Threshold, string? Model);

    private sealed record MatchPart(bool? IsMatch, string? Metric, decimal? Distance, decimal? Threshold, string? Model);

    private sealed record ErrorBody(string? Code);
}
