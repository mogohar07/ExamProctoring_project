using System.Text.RegularExpressions;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Reads the activation token from a captured activation email (TL-A) and posts it to POST /api/auth/activate.
public static partial class ActivationLinks
{
    public const string ActivatePath = "/api/auth/activate";

    public static string TokenFrom(string body) => Uri.UnescapeDataString(LinkToken().Match(body).Groups[1].Value);

    public static string LatestToken(ApiFactory factory, string email) => TokenFrom(factory.Emails.To(email)[^1].TextBody);

    public static Task<HttpResponseMessage> ActivateAsync(AuthApi api, string token, string password) =>
        api.PostJsonAsync(ActivatePath, new { token, newPassword = password, confirmPassword = password });

    [GeneratedRegex(@"/activate-account\?token=([A-Za-z0-9_\-%]+)")]
    private static partial Regex LinkToken();
}
