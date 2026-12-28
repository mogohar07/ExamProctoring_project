using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExamProctoring.Application.AiProctoring;
using ExamProctoring.Domain.Proctoring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Ai;

// Calls the Examora AI service (docs/EXAMORA_AI_INTEGRATION.md §4) on the instance the caller names. X-API-Key is sent on
// every call except GET /health. An answer is used only when it has the expected shape and echoes the ids that were sent;
// a timeout, a connection error or anything outside the contract is AiServiceException with status 0, so it can never be
// read as a pass. Images, client tokens, response bodies and the key are never logged.
public sealed partial class ExamoraAiClient(HttpClient http, IOptions<AiProctoringOptions> options, ILogger<ExamoraAiClient> logger)
    : IAiProctoringClient
{
    // A clip is about 14 s of 640x480 video; a screenshot is a JPEG. A larger answer is refused.
    public const int MaxEvidenceBytes = 50 * 1024 * 1024;

    private const string PreExamPath = "/ws/pre-exam/";
    private const string MonitoringPath = "/ws/exam-monitoring/";

    private AiProctoringOptions Options => options.Value;

    public bool IsEnabled => Options.IsEnabled;

    public async Task<AiInstanceHealth?> HealthAsync(string instanceUrl, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Options.HealthTimeoutSeconds));
            using var response = await http.GetAsync(Address(instanceUrl, "health"), timeout.Token);
            if (!response.IsSuccessStatusCode)
                return null;
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
            return AiResults.Flag(body, "models_ready") is { } ready
                && AiResults.Number(body, "active_sessions") is >= 0 and var active
                && AiResults.Number(body, "max_sessions") is > 0 and var max
                    ? new AiInstanceHealth(ready, active, max)
                    : null;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested
            && exception is OperationCanceledException or HttpRequestException or JsonException or NotSupportedException or InvalidOperationException)
        {
            logger.LogWarning("AI instance {Instance} did not answer its health check.", instanceUrl);
            return null;
        }
    }

    public async Task<AiCreatedSession> CreatePreExamAsync(string instanceUrl, AiSessionIds ids, byte[] referenceImage, CancellationToken ct)
    {
        var body = await SendAsync(HttpMethod.Post, instanceUrl, "pre-exam", new
        {
            student_id = ids.StudentId,
            exam_id = ids.ExamId,
            session_id = ids.SessionId,
            reference_image = Convert.ToBase64String(referenceImage),
        }, ct);
        return Created(body, ids, PreExamPath);
    }

    public async Task<AiCreatedSession> CreateMonitoringAsync(
        string instanceUrl, AiSessionIds ids, string preExamSessionId, AiMonitoringOptions monitoring, CancellationToken ct)
    {
        // The registered photo is not sent again: the AI service uses the one of the passed pre-exam session.
        var body = await SendAsync(HttpMethod.Post, instanceUrl, "exam-monitoring", new
        {
            student_id = ids.StudentId,
            exam_id = ids.ExamId,
            session_id = ids.SessionId,
            pre_exam_session_id = preExamSessionId,
            options = new
            {
                phone_detection = monitoring.PhoneDetection,
                eye_tracking = monitoring.EyeTracking,
                evidence = monitoring.Evidence,
                test_mode_interval = monitoring.TestModeIntervalSeconds,
            },
        }, ct);
        return Created(body, ids, MonitoringPath);
    }

    public async Task<AiSessionState> GetSessionAsync(string instanceUrl, string sessionId, CancellationToken ct)
    {
        var body = await SendAsync(HttpMethod.Get, instanceUrl, $"sessions/{Id(sessionId)}", null, ct);
        if (AiResults.Text(body, "session_id") != sessionId
            || AiResults.Text(body, "student_id") is not { } studentId
            || AiResults.Text(body, "exam_id") is not { } examId
            || AiResults.Text(body, "state") is not { } state)
            throw Invalid("GET /sessions/{id}");
        JsonElement? last = body.TryGetProperty("last", out var l) && l.ValueKind == JsonValueKind.Object ? l : null;
        JsonElement? final = body.TryGetProperty("final", out var f) && f.ValueKind == JsonValueKind.Object ? f : null;
        return new AiSessionState(sessionId, studentId, examId, state, AiResults.Flag(body, "connected") == true,
            last is { } view ? AiResults.Text(view, "status") : null,
            last is { } attempts ? AiResults.Number(attempts, "attempt") : null,
            final);
    }

    public async Task<bool> ProctorResetAsync(string instanceUrl, string sessionId, CancellationToken ct) =>
        AiResults.Flag(await SendAsync(HttpMethod.Post, instanceUrl, $"pre-exam/{Id(sessionId)}/proctor-reset", null, ct), "reset")
            ?? throw Invalid("POST /pre-exam/{id}/proctor-reset");

    public async Task<JsonElement> StopAsync(string instanceUrl, string sessionId, string reason, CancellationToken ct)
    {
        var body = await SendAsync(HttpMethod.Post, instanceUrl, "stop-monitoring", new { session_id = Id(sessionId), reason }, ct);
        return AiResults.Text(body, "session_id") == sessionId ? body : throw Invalid("POST /stop-monitoring");
    }

    public async Task<IReadOnlyList<JsonElement>> ViolationsAsync(string instanceUrl, string sessionId, CancellationToken ct)
    {
        var body = await SendAsync(HttpMethod.Get, instanceUrl, $"sessions/{Id(sessionId)}/violations", null, ct);
        return AiResults.Text(body, "session_id") == sessionId && body.TryGetProperty("violations", out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray()]
            : throw Invalid("GET /sessions/{id}/violations");
    }

    public async Task<AiEvidenceDownload> DownloadEvidenceAsync(
        string instanceUrl, string sessionId, string violationId, AiEvidenceKind kind, CancellationToken ct)
    {
        var expected = kind == AiEvidenceKind.Video ? "video/mp4" : "image/jpeg";
        var path = $"sessions/{Id(sessionId)}/evidence/{Id(violationId)}/{(kind == AiEvidenceKind.Video ? "video" : "screenshot")}";
        return await CallAsync(HttpMethod.Get, instanceUrl, path, null, async (response, token) =>
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new AiEvidenceDownload(AiEvidenceOutcome.NotFound, null, null);
            if (response.StatusCode == HttpStatusCode.Conflict)
                return new AiEvidenceDownload(AiEvidenceOutcome.NotReady, null, null);
            if (!response.IsSuccessStatusCode)
                throw await ErrorAsync(response, path, token);
            if (response.Content.Headers.ContentType?.MediaType != expected || response.Content.Headers.ContentLength is > MaxEvidenceBytes)
                throw Invalid("evidence file");
            return new AiEvidenceDownload(AiEvidenceOutcome.Saved, await ReadLimitedAsync(response.Content, token), expected);
        }, ct);
    }

    private Task<JsonElement> SendAsync(HttpMethod method, string instanceUrl, string path, object? body, CancellationToken ct) =>
        CallAsync(method, instanceUrl, path, body, async (response, token) =>
        {
            if (!response.IsSuccessStatusCode)
                throw await ErrorAsync(response, path, token);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            return json.ValueKind == JsonValueKind.Object ? json : throw Invalid(path);
        }, ct);

    private async Task<T> CallAsync<T>(HttpMethod method, string instanceUrl, string path, object? body,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Options.RequestTimeoutSeconds));
        using var request = new HttpRequestMessage(method, Address(instanceUrl, path));
        if (body is not null)
            request.Content = JsonContent.Create(body);
        request.Headers.Add("X-API-Key", Options.ApiKey);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return await read(response, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiServiceException(0, AiErrorCodes.Unavailable, "The AI service did not answer in time.");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw new AiServiceException(0, AiErrorCodes.Unavailable, "The AI service could not be reached.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw Invalid(path);
        }
    }

    // {"status":"error","error":code,"message"}; a wrong key is {"detail":...} with 401, a validation error 422 with a list.
    private async Task<AiServiceException> ErrorAsync(HttpResponseMessage response, string path, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        string? code = null;
        try
        {
            code = AiResults.Text(await response.Content.ReadFromJsonAsync<JsonElement>(ct), "error");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
        }
        if (code is null || !ErrorCode().IsMatch(code))
            code = status == 401 ? AiErrorCodes.Unauthorized : status == 404 ? AiErrorCodes.SessionNotFound : "error";
        if (status == 401)
            logger.LogError("The AI service refused the API key (AiProctoring:ApiKey).");
        return new AiServiceException(status, code, $"The AI service answered {status} ({code}) to {RoutePattern().Replace(path, "/{id}")}.");
    }

    private static AiCreatedSession Created(JsonElement body, AiSessionIds ids, string websocketPrefix)
    {
        if (AiResults.Text(body, "session_id") != ids.SessionId || AiResults.Text(body, "student_id") != ids.StudentId
            || AiResults.Text(body, "exam_id") != ids.ExamId
            || AiResults.Text(body, "websocket_path") != websocketPrefix + ids.SessionId
            || AiResults.Text(body, "client_token") is not { Length: >= 16 and <= 512 } token)
            throw Invalid("session creation");
        return new AiCreatedSession(ids.SessionId, AiResults.Text(body, "program") ?? string.Empty, websocketPrefix + ids.SessionId, token,
            (int)(AiResults.Decimal(body, "token_expires_in") ?? 0));
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxEvidenceBytes)
                throw Invalid("evidence file");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static Uri Address(string instanceUrl, string path) => new(new Uri(instanceUrl.TrimEnd('/') + "/"), path);

    // Every id in a path is checked, so it can never change the path.
    private static string Id(string value) => AiIds.IsValid(value) && value is not ("." or "..")
        ? value
        : throw new AiServiceException(0, AiErrorCodes.Unavailable, "An AI session id has an invalid format.");

    private static AiServiceException Invalid(string what) =>
        new(0, AiErrorCodes.Unavailable, $"The AI service answered outside the contract ({what}).");

    [GeneratedRegex("^[a-z0-9_]{1,60}\\z")]
    private static partial Regex ErrorCode();

    [GeneratedRegex("(?<=(sessions|pre-exam|evidence))/[A-Za-z0-9._-]+")]
    private static partial Regex RoutePattern();
}
