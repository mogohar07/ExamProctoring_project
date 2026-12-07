using System.Net;
using ExamProctoring.Api.Hosting;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace ExamProctoring.IntegrationTests;

// Staging/production start-up checks (CORS origins, AllowedHosts, reset link address) and the hosting settings of a
// non-Development environment.
[Collection(ApiCollection.Name)]
public sealed class HostingTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void GoodStagingSettings_HaveNoProblems()
    {
        var problems = HostingChecks.Problems(Config(
            ("Cors:WebExamOrigins:0", "https://examora-web.runasp.net"),
            ("Cors:WebExamOrigins:1", "http://localhost:5173"),
            ("Cors:AllowLocalhostOrigins", "true"),
            ("AllowedHosts", "examora-api.runasp.net"),
            ("Email:Mode", "Disabled")));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("*", "wildcards")]
    [InlineData("https://*.example.com", "wildcards")]
    [InlineData("http://examora.example", "must use https")]
    [InlineData("https://examora.example/app", "no path")]
    [InlineData("https://examora.example/", "no path")]
    [InlineData("examora.example", "absolute origin")]
    [InlineData("http://localhost:5173", "AllowLocalhostOrigins")]
    public void BadOrigins_AreReported(string origin, string expected)
    {
        var problems = HostingChecks.Problems(Config(("Cors:WebExamOrigins:0", origin), ("AllowedHosts", "api.example")));
        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void MissingOrigins_AnyHost_AndAnHttpResetLink_AreReported()
    {
        var problems = HostingChecks.Problems(Config(
            ("AllowedHosts", "*"), ("Email:Mode", "Smtp"), ("PasswordReset:FrontendBaseUrl", "http://localhost:5173")));
        Assert.Contains(problems, p => p.StartsWith("Cors:WebExamOrigins is empty", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("AllowedHosts", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("PasswordReset:FrontendBaseUrl", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("FaceVerification:Provider")]
    [InlineData("PracticeGeneration:Provider")]
    public void AiServiceOverHttp_IsReported_ForEveryFeatureThatUsesIt(string providerSetting)
    {
        var settings = new (string, string?)[]
        {
            ("Cors:WebExamOrigins:0", "https://examora-web.runasp.net"), ("AllowedHosts", "examora-api.runasp.net"),
            (providerSetting, "AiService"), ("AiService:BaseUrl", "http://ai.example/"),
        };
        Assert.Contains(HostingChecks.Problems(Config(settings)), p => p.Contains(providerSetting, StringComparison.Ordinal));
        settings[^1] = ("AiService:BaseUrl", "https://ai.example/");
        Assert.Empty(HostingChecks.Problems(Config(settings)));
    }

    [Fact]
    public void Staging_WithUnsafeSettings_RefusesToStart()
    {
        using var staging = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Staging");
            builder.UseSetting("AllowedHosts", "*");
        });
        var error = Assert.ThrowsAny<Exception>(() => staging.CreateClient());
        var message = error.ToString();
        Assert.Contains("The API cannot start with these settings", message);
        Assert.Contains("AllowedHosts", message);
    }

    // D5: Pickup writes emails (with their reset links) to disk, so it is refused outside Development. The other settings
    // are good, so the email check is the one that stops the start.
    [Fact]
    public void Staging_WithPickupEmail_RefusesToStart()
    {
        using var staging = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Staging");
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("Cors:WebExamOrigins:0", "https://examora-web.example");
            builder.UseSetting("PasswordReset:FrontendBaseUrl", "https://examora-web.example");
            builder.UseSetting("Email:Mode", "Pickup");
        });
        var error = Assert.ThrowsAny<Exception>(() => staging.CreateClient());
        Assert.Contains("Email:Mode Pickup is allowed only in the Development environment (this is 'Staging')", error.ToString());
    }

    [Fact]
    public async Task Staging_WithGoodSettings_Starts_AndEnforcesHostsAndCors()
    {
        using var staging = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Staging");
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("Cors:WebExamOrigins:0", "https://examora-web.example");
        });
        var client = staging.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Ct)).StatusCode);

        var otherHost = new HttpRequestMessage(HttpMethod.Get, "/health");
        otherHost.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(otherHost, Ct)).StatusCode);

        var allowed = await client.SendAsync(Preflight("https://examora-web.example"), Ct);
        Assert.Equal("https://examora-web.example", allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var refused = await client.SendAsync(Preflight("https://evil.example"), Ct);
        Assert.False(refused.Headers.Contains("Access-Control-Allow-Origin"));

        // No OpenAPI document or Swagger UI outside Development unless Swagger:Enabled is set.
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json", Ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/swagger/index.html", Ct)).StatusCode);
    }

    // Swagger:Enabled lets the React and Flutter developers read and try the staging API.
    [Fact]
    public async Task Staging_WithSwaggerEnabled_ServesTheDocumentAndSwaggerUi()
    {
        using var staging = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Staging");
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("Cors:WebExamOrigins:0", "https://examora-web.example");
            builder.UseSetting("Swagger:Enabled", "true");
        });
        var client = staging.CreateClient();

        var document = await client.GetAsync("/openapi/v1.json", Ct);
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Contains("\"bearer\"", await document.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/swagger/index.html", Ct)).StatusCode);
    }

    [Fact]
    public void Production_WithSwaggerEnabled_RefusesToStart()
    {
        using var production = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("Cors:WebExamOrigins:0", "https://examora-web.example");
            builder.UseSetting("Swagger:Enabled", "true");
        });
        var error = Assert.ThrowsAny<Exception>(() => production.CreateClient());
        Assert.Contains("Swagger:Enabled is not allowed in the Production environment", error.ToString());
    }

    [Fact]
    public void ForwardedHeaders_WithAnInvalidProxyAddress_RefusesToStart()
    {
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ForwardedHeaders:Enabled", "true");
            builder.UseSetting("ForwardedHeaders:KnownProxies:0", "not-an-ip");
        });
        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient());
        Assert.Contains("ForwardedHeaders:KnownProxies", error.ToString());
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/login");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        return request;
    }
}
