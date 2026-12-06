using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// POST /api/auth/forgot-password and /api/auth/reset-password.
[Collection(ApiCollection.Name)]
public sealed partial class PasswordResetTests(ApiFactory factory)
{
    private const string Generic = "If an account exists for this email, password reset instructions have been sent.";
    private const string NewPassword = "Resetpassw0rd";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UnknownEmail_GetsTheGenericAnswer_AndNoEmail()
    {
        var email = $"nobody.{Guid.NewGuid():N}@example.com";

        var response = await _api.PostJsonAsync("/api/auth/forgot-password", new { email });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Generic, await MessageAsync(response));
        Assert.Empty(factory.Emails.To(email));
    }

    [Fact]
    public async Task KnownEmail_GetsTheSameAnswer_AndAResetLink_StoredOnlyAsAHash()
    {
        var user = await _api.CreateUserAsync(RoleNames.Student);

        var response = await _api.PostJsonAsync("/api/auth/forgot-password", new { email = user.Email!.ToUpperInvariant() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Generic, await MessageAsync(response));
        var token = TokenFrom(Assert.Single(factory.Emails.To(user.Email!)).TextBody);
        Assert.DoesNotContain(token, await response.Content.ReadAsStringAsync(Ct));

        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().PasswordResetTokens.AsNoTracking()
            .SingleAsync(t => t.UserId == user.Id, Ct);
        Assert.Equal(Hash(token), stored.TokenHash);
        Assert.NotEqual(token, stored.TokenHash);
    }

    [Fact]
    public async Task Reset_SetsTheNewPassword_EndsEverySession_AndTheLinkWorksOnce()
    {
        var user = await _api.CreateUserAsync(RoleNames.Instructor);
        var session = await _api.LoginAsync(user);
        var token = await RequestTokenAsync(user.Email!);

        var reset = await ResetAsync(token, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostLoginAsync(user.Email!, NewPassword)).StatusCode);
        using (await AssertProblemAsync(await _api.PostLoginAsync(user.Email!, Password), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials)) { }
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.RefreshAsync(session.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.GetAsync("/api/auth/me", session.AccessToken)).StatusCode);

        using var again = await AssertProblemAsync(await ResetAsync(token, "Anotherpassw0rd"), HttpStatusCode.BadRequest, ErrorCodes.ResetTokenInvalid);
    }

    [Fact]
    public async Task ExpiredLink_IsRefused()
    {
        var user = await _api.CreateUserAsync(RoleNames.Student);
        var token = await RequestTokenAsync(user.Email!);

        using (factory.Clock.Advance(TimeSpan.FromMinutes(31)))
        {
            using var problem = await AssertProblemAsync(await ResetAsync(token, NewPassword), HttpStatusCode.BadRequest, ErrorCodes.ResetTokenExpired);
        }
    }

    [Fact]
    public async Task UnknownToken_WeakPassword_AndMismatch_AreRefused()
    {
        using (await AssertProblemAsync(await ResetAsync("not-a-real-token", NewPassword), HttpStatusCode.BadRequest, ErrorCodes.ResetTokenInvalid)) { }

        var user = await _api.CreateUserAsync(RoleNames.Student);
        var token = await RequestTokenAsync(user.Email!);
        using (var weak = await AssertProblemAsync(await ResetAsync(token, "short"), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(weak.RootElement.GetProperty("errors").TryGetProperty("newPassword", out _));
        var mismatch = await _api.PostJsonAsync("/api/auth/reset-password", new { token, newPassword = NewPassword, confirmPassword = "Different1x" });
        using (var problem = await AssertProblemAsync(mismatch, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("confirmPassword", out _));

        // The token was not used up by the failed attempts.
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(token, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task DeactivatedAccount_GetsTheGenericAnswer_AndNoEmail()
    {
        var user = await _api.CreateUserAsync(RoleNames.Student);
        await _api.UpdateUserAsync(user.Id, u => u.AccountStatus = AccountStatus.Deactivated);

        var response = await _api.PostJsonAsync("/api/auth/forgot-password", new { email = user.Email });

        Assert.Equal(Generic, await MessageAsync(response));
        Assert.Empty(factory.Emails.To(user.Email!));
    }

    [Fact]
    public async Task MoreThanThreeRequestsAnHour_SendNothingMore_ButAnswerTheSame()
    {
        var user = await _api.CreateUserAsync(RoleNames.Student);

        for (var i = 0; i < 5; i++)
            Assert.Equal(Generic, await MessageAsync(await _api.PostJsonAsync("/api/auth/forgot-password", new { email = user.Email })));

        Assert.Equal(3, factory.Emails.To(user.Email!).Count);
    }

    private async Task<string> RequestTokenAsync(string email)
    {
        Assert.Equal(HttpStatusCode.OK, (await _api.PostJsonAsync("/api/auth/forgot-password", new { email })).StatusCode);
        return TokenFrom(factory.Emails.To(email)[^1].TextBody);
    }

    private Task<HttpResponseMessage> ResetAsync(string token, string password) =>
        _api.PostJsonAsync("/api/auth/reset-password", new { token, newPassword = password, confirmPassword = password });

    private static string TokenFrom(string body) => Uri.UnescapeDataString(LinkToken().Match(body).Groups[1].Value);

    private static async Task<string?> MessageAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("message").GetString();
    }

    [GeneratedRegex(@"/reset-password\?token=([A-Za-z0-9_\-%]+)")]
    private static partial Regex LinkToken();
}
