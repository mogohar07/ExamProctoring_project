using ExamProctoring.Application.Abstractions;

namespace ExamProctoring.Api.Authorization;

// The request's Origin compared with Cors:WebExamOrigins (exact, case-insensitive scheme and host).
public sealed class HttpClientContext(IHttpContextAccessor httpContextAccessor, IConfiguration configuration) : IClientContext
{
    public bool IsWebExamOrigin => IsAllowed(httpContextAccessor.HttpContext?.Request.Headers.Origin.ToString(), configuration);

    public static bool IsAllowed(string? origin, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(origin))
            return false;
        var allowed = configuration.GetSection("Cors:WebExamOrigins").Get<string[]>() ?? [];
        return allowed.Any(a => string.Equals(a.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }
}
