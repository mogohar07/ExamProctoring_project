using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Settings;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// GET and PUT /api/admin/settings. What the attempts setting does at the camera check: StudentExamTests.AiProctoring.
[Collection(ApiCollection.Name)]
public sealed class AdminSettingsTests(ApiFactory factory)
{
    private const string Url = "/api/admin/settings";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnAdminChangesTheAttempts_AndTheChangeIsAuditedOnce()
    {
        var user = await _api.CreateUserAsync(RoleNames.Admin);
        var admin = (await _api.LoginAsync(user)).AccessToken;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.SystemSettings.ExecuteDeleteAsync(Ct);

        // Never changed: the default, and nobody to name.
        var before = (await JsonAsync(await SendAsync(HttpMethod.Get, Url, admin))).RootElement;
        Assert.Equal((3, 1, 10, 3), (Number(before, "faceVerificationMaxAttempts"), Number(before, "faceVerificationMaxAttemptsMinimum"),
            Number(before, "faceVerificationMaxAttemptsMaximum"), Number(before, "faceVerificationMaxAttemptsDefault")));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (before.GetProperty("updatedAt").ValueKind, before.GetProperty("updatedByName").ValueKind));

        try
        {
            foreach (var expected in new[] { 7, 7, 1 })
            {
                var saved = await SendAsync(HttpMethod.Put, Url, admin, new { faceVerificationMaxAttempts = expected });
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
                Assert.Equal(expected, Number((await JsonAsync(saved)).RootElement, "faceVerificationMaxAttempts"));
            }
            var after = (await JsonAsync(await SendAsync(HttpMethod.Get, Url, admin))).RootElement;
            Assert.Equal((1, user.FullName), (Number(after, "faceVerificationMaxAttempts"), after.GetProperty("updatedByName").GetString()));

            // Saving the same number again is not a change.
            Assert.Equal(["from=3;to=7", "from=7;to=1"], await db.AuditLog
                .Where(e => e.Action == "settings.update" && e.ActorId == user.Id && e.TargetId == SystemSettingKeys.FaceVerificationMaxAttempts)
                .OrderBy(e => e.Id).Select(e => e.Details!).ToListAsync(Ct));
        }
        finally
        {
            await db.SystemSettings.ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("{\"faceVerificationMaxAttempts\":0}")]
    [InlineData("{\"faceVerificationMaxAttempts\":11}")]
    [InlineData("{\"faceVerificationMaxAttempts\":-1}")]
    [InlineData("{\"faceVerificationMaxAttempts\":null}")]
    [InlineData("{}")]
    public async Task ANumberOutOfRange_IsRefused(string body)
    {
        var admin = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Admin))).AccessToken;
        using var problem = await AssertProblemAsync(await SendAsync(HttpMethod.Put, Url, admin, JsonSerializer.Deserialize<JsonElement>(body)),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.Contains("faceVerificationMaxAttempts", problem.RootElement.GetProperty("errors").EnumerateObject().Select(e => e.Name),
            StringComparer.OrdinalIgnoreCase);
        Assert.Equal(3, Number((await JsonAsync(await SendAsync(HttpMethod.Get, Url, admin))).RootElement, "faceVerificationMaxAttempts"));
    }

    [Theory]
    [InlineData(RoleNames.Instructor)]
    [InlineData(RoleNames.Student)]
    public async Task OnlyAdminsSeeAndChangeTheSettings(string role)
    {
        var token = (await _api.LoginAsync(await _api.CreateUserAsync(role))).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, Url, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, Url, token, new { faceVerificationMaxAttempts = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(Url, Ct)).StatusCode);
    }

    private static int Number(JsonElement element, string name) => element.GetProperty(name).GetInt32();

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) }, Ct);
    }

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
