namespace ExamProctoring.Infrastructure.Ai;

// "AiService" in configuration: the AI team's HTTP service (docs/AI_SERVICE_CONTRACT.md). Used only by the features whose
// provider is set to AiService (FaceVerification:Provider). The key is never in appsettings: use user secrets in
// development and the AiService__ApiKey environment variable in deployment.
public sealed class AiServiceOptions
{
    public const string SectionName = "AiService";

    // For example https://ai.examora.example/ (HTTPS outside Development).
    public string BaseUrl { get; set; } = string.Empty;

    public string? ApiKey { get; set; }

    // Contract §1: face endpoints 10 s, question generation 120 s.
    public int FaceTimeoutSeconds { get; set; } = 10;

    public int GenerationTimeoutSeconds { get; set; } = 120;

    public bool HasValidBaseUrl() =>
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.UserInfo);
}
