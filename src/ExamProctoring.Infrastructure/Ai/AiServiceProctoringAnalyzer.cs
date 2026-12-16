using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExamProctoring.Application.Identity;
using ExamProctoring.Application.Proctoring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Ai;

// FaceVerification:Provider = AiService. Calls POST /v1/proctoring/frame of the AI service (docs/AI_SERVICE_CONTRACT.md
// §4b). The answer is checked strictly (requestId, types, ranges, a phone "detected" that agrees with its score); any
// failure throws FaceServiceUnavailableException and is never an incident. Images and the API key are never logged.
public sealed class AiServiceProctoringAnalyzer(HttpClient http, IOptions<AiServiceOptions> options, ILogger<AiServiceProctoringAnalyzer> logger)
    : IProctoringFrameAnalyzer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> Directions = ["CENTER", "LEFT", "RIGHT", "DOWN", "UP", "AWAY", "CLOSED", "NO_FACE"];

    public bool IsEnabled => true;

    public async Task<FrameAnalysis> AnalyzeFrameAsync(FaceImage frame, GazeBaseline? baseline, CancellationToken ct)
    {
        var requestId = Guid.NewGuid().ToString();
        var body = new
        {
            requestId,
            image = new { contentType = frame.ContentType, data = Convert.ToBase64String(frame.Content) },
            gazeBaseline = baseline is null ? null : new { headYaw = baseline.HeadYaw, irisH = baseline.IrisH, headPitch = baseline.HeadPitch, eyeV = baseline.EyeV },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/proctoring/frame") { Content = JsonContent.Create(body, options: Json) };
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
                logger.LogWarning("The AI service answered the frame with {Status}, request {RequestId}.", (int)response.StatusCode, requestId);
                throw new FaceServiceUnavailableException($"status {(int)response.StatusCode}");
            }

            FrameResponse? parsed;
            try
            {
                parsed = await response.Content.ReadFromJsonAsync<FrameResponse>(Json, ct);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                throw Invalid("response is not valid JSON for the contract", exception);
            }

            if (parsed is null || parsed.RequestId != requestId)
                throw Invalid("requestId missing or different");
            if (parsed.FaceCount is not { } faces || faces is < 0 or > 100)
                throw Invalid("faceCount is required (0-100)");

            PhoneFinding? phone = null;
            if (parsed.Phone is { } p)
            {
                if (p.Detected is not { } detected || p.Confidence is not { } confidence || p.Threshold is not { } threshold
                    || confidence is < 0 or > 1 || threshold is <= 0 or > 1 || detected != (confidence >= threshold))
                    throw Invalid("phone needs detected, confidence (0-1) and threshold (0-1) that agree");
                phone = new PhoneFinding(detected, confidence);
            }

            GazeFinding? gaze = null;
            if (parsed.Gaze is { } g)
            {
                if (g.FaceFound is not { } found || g.HeadYaw is not { } yaw || g.IrisH is not { } iris || g.HeadPitch is not { } pitch || g.EyeV is not { } eyeV
                    || new[] { yaw, iris, pitch, eyeV }.Any(v => Math.Abs(v) > 10)
                    || (g.Direction is not null && !Directions.Contains(g.Direction)))
                    throw Invalid("gaze needs faceFound, headYaw, irisH, headPitch, eyeV (|x| <= 10) and a known direction");
                gaze = new GazeFinding(found, g.Direction, yaw, iris, pitch, eyeV);
            }

            return new FrameAnalysis(faces, phone, gaze);
        }
    }

    private static FaceServiceUnavailableException Invalid(string reason, Exception? inner = null) => new($"invalid response: {reason}", inner);

    private sealed record FrameResponse(string? RequestId, int? FaceCount, PhonePart? Phone, GazePart? Gaze);

    private sealed record PhonePart(bool? Detected, decimal? Confidence, decimal? Threshold);

    private sealed record GazePart(bool? FaceFound, string? Direction, decimal? HeadYaw, decimal? IrisH, decimal? HeadPitch, decimal? EyeV);
}

// FaceVerification:Provider is not AiService: no frame is analysed (the endpoint answers ai_not_configured).
public sealed class DisabledProctoringAnalyzer : IProctoringFrameAnalyzer
{
    public bool IsEnabled => false;

    public Task<FrameAnalysis> AnalyzeFrameAsync(FaceImage frame, GazeBaseline? baseline, CancellationToken ct) =>
        throw new FaceServiceUnavailableException("Exam monitoring is not configured.");
}
