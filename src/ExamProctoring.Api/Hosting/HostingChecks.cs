namespace ExamProctoring.Api.Hosting;

// Start-up checks for every environment except Development (Staging, Production). The API refuses to start with a clear
// list of problems instead of running with settings that silently break the website or weaken security:
//  - Cors:WebExamOrigins must list at least one origin; each must be an absolute https origin (scheme and host, optional
//    port, no path) and never "*". http://localhost or http://127.0.0.1 origins are accepted only with
//    Cors:AllowLocalhostOrigins=true (staging, so frontend developers can call the staging API from their machines).
//  - AllowedHosts must name the API host(s), not "*".
//  - PasswordReset:FrontendBaseUrl must be an absolute https URL when email is enabled (reset links point there).
//  - AiService:BaseUrl must be https when a feature uses the AI service (FaceVerification:Provider or
//    PracticeGeneration:Provider = AiService): face photos and lecture text are sent to it.
// No value of a secret is read or reported.
public static class HostingChecks
{
    public static IReadOnlyList<string> Problems(IConfiguration configuration)
    {
        var problems = new List<string>();
        var allowLocalhost = configuration.GetValue<bool>("Cors:AllowLocalhostOrigins");

        var origins = configuration.GetSection("Cors:WebExamOrigins").Get<string[]>() ?? [];
        if (origins.Length == 0)
            problems.Add("Cors:WebExamOrigins is empty: the website could not call the API or start exams. Set Cors__WebExamOrigins__0 to the website origin, for example https://examora.example.");
        foreach (var origin in origins)
        {
            if (OriginProblem(origin, allowLocalhost) is { } problem)
                problems.Add($"Cors:WebExamOrigins entry '{origin}': {problem}");
        }

        var hosts = configuration["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(hosts) || hosts.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(h => h == "*"))
            problems.Add("AllowedHosts must list the API host name(s), for example examora-api.runasp.net (not \"*\").");

        var emailMode = configuration["Email:Mode"];
        if (!string.IsNullOrWhiteSpace(emailMode) && !emailMode.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
        {
            var resetUrl = configuration["PasswordReset:FrontendBaseUrl"];
            if (!Uri.TryCreate(resetUrl, UriKind.Absolute, out var reset) || reset.Scheme != Uri.UriSchemeHttps)
                problems.Add("PasswordReset:FrontendBaseUrl must be the website's https address when email is enabled (reset links point to it).");
        }

        var aiServiceIsHttps = Uri.TryCreate(configuration["AiService:BaseUrl"], UriKind.Absolute, out var ai) && ai.Scheme == Uri.UriSchemeHttps;
        if (string.Equals(configuration["FaceVerification:Provider"], "AiService", StringComparison.OrdinalIgnoreCase) && !aiServiceIsHttps)
            problems.Add("AiService:BaseUrl must be an https address when FaceVerification:Provider is AiService (face photos are sent to it).");
        if (string.Equals(configuration["PracticeGeneration:Provider"], "AiService", StringComparison.OrdinalIgnoreCase) && !aiServiceIsHttps)
            problems.Add("AiService:BaseUrl must be an https address when PracticeGeneration:Provider is AiService (students' lecture text is sent to it).");

        return problems;
    }

    private static string? OriginProblem(string origin, bool allowLocalhost)
    {
        if (origin.Trim() == "*" || origin.Contains('*'))
            return "wildcards are not allowed.";
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            return "not an absolute origin (use scheme://host[:port]).";
        if (uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || origin.TrimEnd().EndsWith('/'))
            return "an origin has no path, query or trailing slash.";
        if (uri.Scheme == Uri.UriSchemeHttps)
            return null;
        if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            return allowLocalhost ? null : "http://localhost origins need Cors:AllowLocalhostOrigins=true (staging only).";
        return "must use https.";
    }
}
