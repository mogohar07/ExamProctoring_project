namespace ExamProctoring.Application.AiProctoring;

// "AiProctoring" in configuration: the Examora AI service (docs/EXAMORA_AI_INTEGRATION.md). Off unless Enabled is true.
// The API key and the webhook secret come from user secrets or environment variables (AiProctoring__ApiKey,
// AiProctoring__WebhookSecret) and never leave the server. Checked when the API starts.
public sealed class AiProctoringOptions
{
    public const string SectionName = "AiProctoring";

    public bool Enabled { get; set; }

    // The AI service instances. One instance serves about 4 students at a time; a session stays on the instance that
    // created it.
    public List<AiInstanceOptions> Instances { get; set; } = [];

    // Sent as X-API-Key on every call except GET /health.
    public string? ApiKey { get; set; }

    // The HMAC-SHA256 key of the X-Examora-Signature header of the AI service's webhooks.
    public string? WebhookSecret { get; set; }

    // One HTTP call to the AI service (POST /stop-monitoring can take a few seconds: it writes the evidence clips).
    public int RequestTimeoutSeconds { get; set; } = 30;

    // GET /health when choosing an instance for a new session.
    public int HealthTimeoutSeconds { get; set; } = 3;

    // Sent in POST /exam-monitoring options.
    public bool PhoneDetection { get; set; } = true;

    public bool EyeTracking { get; set; } = true;

    public bool Evidence { get; set; } = true;

    // Testing only (the AI service must allow test mode): the random identity check interval in seconds instead of 300.
    public int? TestModeIntervalSeconds { get; set; }

    // The background job: how often it runs, reads the active sessions and retries a video that is not ready yet.
    public int WorkerIntervalSeconds { get; set; } = 3;

    public int ReconcileIntervalSeconds { get; set; } = 60;

    public int VideoRetrySeconds { get; set; } = 5;

    public int VideoMaxWaitSeconds { get; set; } = 120;

    // A stop that still fails after this long (the AI service is gone) is given up and the session marked Lost.
    public int StopGiveUpMinutes { get; set; } = 15;

    // The largest webhook body accepted (a final result lists every warning of the session).
    public int MaxWebhookBytes { get; set; } = 2 * 1024 * 1024;

    // The verification attempts of one pre-exam session (the AI's rule; shown to the student).
    public int PreExamMaxAttempts { get; set; } = 3;

    public bool IsEnabled =>
        Enabled && Instances.Count > 0 && !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(WebhookSecret);

    public IEnumerable<string> Problems(bool development)
    {
        if (!Enabled)
            yield break;
        if (Instances.Count == 0)
            yield return "AiProctoring:Instances needs at least one instance (Url and WsUrl).";
        for (var i = 0; i < Instances.Count; i++)
        {
            var instance = Instances[i];
            if (!IsUrl(instance.Url, development ? ["http", "https"] : ["https"]))
                yield return $"AiProctoring:Instances:{i}:Url must be an absolute {(development ? "http(s)" : "https")} URL with no path, query or credentials.";
            if (!IsUrl(instance.WsUrl, development ? ["ws", "wss"] : ["wss"]))
                yield return $"AiProctoring:Instances:{i}:WsUrl must be an absolute {(development ? "ws(s)" : "wss")} URL with no path, query or credentials.";
        }
        if (string.IsNullOrWhiteSpace(ApiKey) || ApiKey.Trim().Length < (development ? 6 : 24))
            yield return "AiProctoring:ApiKey is required (user secrets or the AiProctoring__ApiKey environment variable); at least 24 characters outside Development.";
        if (string.IsNullOrWhiteSpace(WebhookSecret) || WebhookSecret.Trim().Length < (development ? 6 : 24))
            yield return "AiProctoring:WebhookSecret is required (user secrets or the AiProctoring__WebhookSecret environment variable); at least 24 characters outside Development.";
        if (RequestTimeoutSeconds is < 5 or > 120 || HealthTimeoutSeconds is < 1 or > 30)
            yield return "AiProctoring:RequestTimeoutSeconds must be 5-120 and HealthTimeoutSeconds 1-30.";
        if (WorkerIntervalSeconds is < 1 or > 60 || ReconcileIntervalSeconds is < 10 or > 600 || VideoRetrySeconds is < 1 or > 60
            || VideoMaxWaitSeconds is < 10 or > 900 || StopGiveUpMinutes is < 1 or > 120)
            yield return "AiProctoring job intervals are out of range.";
        if (MaxWebhookBytes is < 16 * 1024 or > 16 * 1024 * 1024 || PreExamMaxAttempts is < 1 or > 10)
            yield return "AiProctoring:MaxWebhookBytes or PreExamMaxAttempts is out of range.";
        if (TestModeIntervalSeconds is < 10 or > 3600)
            yield return "AiProctoring:TestModeIntervalSeconds must be 10-3600 when set.";
    }

    private static bool IsUrl(string? value, string[] schemes) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && schemes.Contains(uri.Scheme)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
        && uri.AbsolutePath.TrimEnd('/') == string.Empty;
}

public sealed class AiInstanceOptions
{
    // The HTTPS base address the backend calls, for example https://ai1.examora.example.
    public string Url { get; set; } = string.Empty;

    // The wss:// base address the student's browser connects to (the same machine as Url).
    public string WsUrl { get; set; } = string.Empty;
}
