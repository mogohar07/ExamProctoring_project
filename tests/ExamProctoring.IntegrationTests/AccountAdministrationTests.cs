using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Admin actions on existing accounts (§6.3, §6.4, D21, D22, U-10): POST /api/admin/accounts/{id}/password-reset,
// /deactivate and /reactivate. The admin is the one seeded at startup (D20).
[Collection(ApiCollection.Name)]
public sealed partial class AccountAdministrationTests(ApiFactory factory)
{
    private const string NewPassword = "Newpassw0rd";

    private static readonly string[] Actions = ["password-reset", "deactivate", "reactivate"];

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Password reset email (U-10, Q18: replaces the temporary-password endpoint) ----

    [Theory]
    [InlineData(RoleNames.Student)]
    [InlineData(RoleNames.Instructor)]
    public async Task PasswordReset_Returns202_QueuesTheResetEmail_ReturnsNoPasswordOrLink_AndChangesNothingYet(string role)
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(role);
        var session = await _api.LoginAsync(user);
        var now = DateTimeOffset.UtcNow.AddSeconds(1);

        HttpResponseMessage response;
        using (factory.Clock.FreezeAt(now))
            response = await SendPasswordResetAsync(user.Id.ToString(), admin.AccessToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(new[] { "message", "linkExpiresAt" }, json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(now.AddMinutes(30), json.RootElement.GetProperty("linkExpiresAt").GetDateTimeOffset());

        // The link goes only to the owner's email, through the outbox, marked as sent by an Admin.
        var email = Assert.Single(factory.Emails.To(user.Email!));
        Assert.Equal(EmailKinds.AdminPasswordReset, email.Kind);
        Assert.Equal(now.AddMinutes(30), email.ExpiresAt);
        Assert.Contains("An Examora administrator sent you this link", email.TextBody);
        var token = TokenFrom(email.TextBody);
        Assert.DoesNotContain(token, body);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.PasswordResetTokens.AsNoTracking().SingleAsync(t => t.UserId == user.Id, Ct);
            Assert.Equal(TokenHashing.Sha256Hex(token), stored.TokenHash);
            Assert.Equal(now.AddMinutes(30), stored.ExpiresAt);
            var outbox = await db.EmailOutbox.AsNoTracking().SingleAsync(m => m.ToAddress == user.Email, Ct);
            Assert.Equal(EmailOutboxStatus.Pending, outbox.Status);
            Assert.Equal(EmailKinds.AdminPasswordReset, outbox.Kind);
            Assert.Equal(now.AddMinutes(30), outbox.ExpiresAt);
            Assert.DoesNotContain(token, outbox.ProtectedBody!);
            var audit = await db.AuditLog.AsNoTracking().SingleAsync(a => a.Action == AuditActions.SendPasswordResetEmail && a.TargetId == user.Id.ToString(), Ct);
            Assert.Equal(await _api.SeedAdminIdAsync(), audit.ActorId);
            Assert.Null(audit.Details);
        }

        // Until the owner uses the link, the account, its password and its sessions stay as they were.
        await AssertUnchangedAsync(user);
        Assert.Equal(HttpStatusCode.OK, (await _api.RefreshAsync(session.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostLoginAsync(user.Email!, Password)).StatusCode);
    }

    [Fact]
    public async Task PasswordReset_TheEmailedLink_SetsANewPassword_ClearsALockout_AndEndsEverySession()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Instructor);
        var session = await _api.LoginAsync(user);
        await _api.UpdateUserAsync(user.Id, u => { u.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(15); u.AccessFailedCount = 5; });

        Assert.Equal(HttpStatusCode.Accepted, (await SendPasswordResetAsync(user.Id.ToString(), admin.AccessToken)).StatusCode);
        var token = TokenFrom(Assert.Single(factory.Emails.To(user.Email!)).TextBody);
        var reset = await _api.PostJsonAsync("/api/auth/reset-password", new { token, newPassword = NewPassword, confirmPassword = NewPassword });

        Assert.True(reset.IsSuccessStatusCode, $"Reset failed with {(int)reset.StatusCode}.");
        await AssertProblemAsync(await _api.RefreshAsync(session.RefreshToken), HttpStatusCode.Unauthorized, ErrorCodes.TokenInvalid);
        await AssertProblemAsync(await _api.PostLoginAsync(user.Email!, Password), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostLoginAsync(user.Email!, NewPassword)).StatusCode);
        var stored = await _api.FindUserAsync(user.Id);
        Assert.False(stored.MustChangePassword);
        Assert.Null(stored.LockoutEnd);
        Assert.Equal(0, stored.AccessFailedCount);
    }

    [Fact]
    public async Task PasswordReset_OnADeactivatedAccount_Returns409AccountNotActive_AndSendsNothing()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(user.Id.ToString(), admin.AccessToken, "Suspended")).StatusCode);
        var deactivated = await _api.FindUserAsync(user.Id);

        await AssertProblemAsync(await SendPasswordResetAsync(user.Id.ToString(), admin.AccessToken), HttpStatusCode.Conflict, ErrorCodes.AccountNotActive);

        Assert.Empty(factory.Emails.To(user.Email!));
        Assert.Equal(0, await ResetTokenCountAsync(user.Id));
        await AssertUnchangedAsync(deactivated);
    }

    [Fact]
    public async Task PasswordReset_SharesTheHourlyLimitWithForgotPassword_ThenReturns429()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);

        Assert.Equal(HttpStatusCode.OK, (await _api.PostJsonAsync("/api/auth/forgot-password", new { email = user.Email })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await SendPasswordResetAsync(user.Id.ToString(), admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await SendPasswordResetAsync(user.Id.ToString(), admin.AccessToken)).StatusCode);
        await AssertProblemAsync(await SendPasswordResetAsync(user.Id.ToString(), admin.AccessToken),
            HttpStatusCode.TooManyRequests, ErrorCodes.PasswordResetLimit);

        Assert.Equal(3, factory.Emails.To(user.Email!).Count);
        Assert.Equal(3, await ResetTokenCountAsync(user.Id));
    }

    [Fact]
    public async Task TheTemporaryPasswordEndpoint_NoLongerExists()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);

        var response = await _api.PostWithoutBodyAsync(ActionPath(user.Id.ToString(), "temporary-password"), admin.AccessToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("temporaryPassword", await response.Content.ReadAsStringAsync(Ct));
        await AssertUnchangedAsync(user);
    }

    // ---- Deactivation ----

    [Theory]
    [InlineData(RoleNames.Student)]
    [InlineData(RoleNames.Instructor)]
    public async Task Deactivate_Returns204_RecordsTheChange_AndEndsEverySession(string role)
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(role);
        var first = await _api.LoginAsync(user);
        var second = await _api.LoginAsync(user);
        var now = DateTimeOffset.UtcNow.AddSeconds(1);

        HttpResponseMessage response;
        using (factory.Clock.FreezeAt(now))
            response = await DeactivateAsync(user.Id.ToString(), admin.AccessToken, "  Left the university  ");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
        var stored = await _api.FindUserAsync(user.Id);
        Assert.Equal(AccountStatus.Deactivated, stored.AccountStatus);
        Assert.Equal(now, stored.StatusChangedAt);
        Assert.Equal(await _api.SeedAdminIdAsync(), stored.StatusChangedById);
        Assert.Equal("Left the university", stored.StatusReason);
        Assert.NotEqual(user.SecurityStamp, stored.SecurityStamp);
        Assert.Equal(user.PasswordHash, stored.PasswordHash);

        // The existing access token fails on its next request, no session can be refreshed, and the right password
        // gets account_deactivated.
        await AssertProblemAsync(await _api.GetAsync("/api/auth/me", first.AccessToken), HttpStatusCode.Unauthorized, ErrorCodes.TokenInvalid);
        await AssertProblemAsync(await _api.RefreshAsync(first.RefreshToken), HttpStatusCode.Unauthorized, ErrorCodes.TokenInvalid);
        await AssertProblemAsync(await _api.RefreshAsync(second.RefreshToken), HttpStatusCode.Unauthorized, ErrorCodes.TokenInvalid);
        Assert.All(await _api.TokensOfUserAsync(user.Id), t => Assert.Equal(RefreshTokenRevocationReasons.AccountDeactivated, t.RevokedReason));
        await AssertProblemAsync(await _api.PostLoginAsync(user.Email!, Password), HttpStatusCode.Forbidden, ErrorCodes.AccountDeactivated);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "reason": null }""")]
    [InlineData("""{ "reason": "" }""")]
    [InlineData("""{ "reason": "   " }""")]
    [InlineData("""{ "reason": "{501}" }""")]
    public async Task Deactivate_WithoutAValidReason_Returns400ValidationFailed_AndChangesNothing(string body)
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);
        var session = await _api.LoginAsync(user);

        var response = await _api.PostRawJsonAsync(ActionPath(user.Id.ToString(), "deactivate"),
            body.Replace("{501}", new string('r', 501)), admin.AccessToken);

        using var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("reason", out _));
        await AssertUnchangedAsync(user);
        Assert.Equal(HttpStatusCode.OK, (await _api.GetAsync("/api/auth/me", session.AccessToken)).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    public async Task Deactivate_WithAMissingOrMalformedBody_Returns400ValidationFailed(string body)
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);

        await AssertProblemAsync(await _api.PostRawJsonAsync(ActionPath(user.Id.ToString(), "deactivate"), body, admin.AccessToken),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        await AssertUnchangedAsync(user);
    }

    [Fact]
    public async Task Deactivate_AcceptsAReasonOf500CharactersAfterTrimming()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);
        var reason = new string('r', 500);

        var response = await DeactivateAsync(user.Id.ToString(), admin.AccessToken, $"  {reason}  ");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(reason, (await _api.FindUserAsync(user.Id)).StatusReason);
    }

    [Fact]
    public async Task DeactivatingADeactivatedAccount_Returns409AccountStatusUnchanged_AndChangesNothing()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Instructor);
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(user.Id.ToString(), admin.AccessToken, "First reason")).StatusCode);
        var deactivated = await _api.FindUserAsync(user.Id);

        using (factory.Clock.Advance(TimeSpan.FromHours(1)))
        {
            await AssertProblemAsync(await DeactivateAsync(user.Id.ToString(), admin.AccessToken, "Second reason"),
                HttpStatusCode.Conflict, ErrorCodes.AccountStatusUnchanged);
        }

        await AssertUnchangedAsync(deactivated);
    }

    // ---- Reactivation ----

    [Fact]
    public async Task Reactivate_Returns204_RecordsTheChange_AndTheUserCanLogInAgain_ButOldSessionsStayEnded()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);
        var session = await _api.LoginAsync(user);
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(user.Id.ToString(), admin.AccessToken, "Suspended")).StatusCode);
        var deactivated = await _api.FindUserAsync(user.Id);
        var later = DateTimeOffset.UtcNow.AddHours(2);

        HttpResponseMessage response;
        using (factory.Clock.FreezeAt(later))
            response = await ReactivateAsync(user.Id.ToString(), admin.AccessToken, "  Appeal accepted  ");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var stored = await _api.FindUserAsync(user.Id);
        Assert.Equal(AccountStatus.Active, stored.AccountStatus);
        Assert.Equal(later, stored.StatusChangedAt);
        Assert.Equal(await _api.SeedAdminIdAsync(), stored.StatusChangedById);
        Assert.Equal("Appeal accepted", stored.StatusReason);
        Assert.NotEqual(deactivated.SecurityStamp, stored.SecurityStamp);

        // Tokens from before the deactivation stay invalid; a new login works.
        await AssertProblemAsync(await _api.GetAsync("/api/auth/me", session.AccessToken), HttpStatusCode.Unauthorized, ErrorCodes.TokenInvalid);
        await AssertProblemAsync(await _api.RefreshAsync(session.RefreshToken), HttpStatusCode.Unauthorized, ErrorCodes.TokenInvalid);
        var newSession = await _api.LoginAsync(user);
        Assert.Equal(HttpStatusCode.OK, (await _api.GetAsync("/test-only/authorization/student", newSession.AccessToken)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{ "reason": null }""")]
    [InlineData("""{ "reason": "   " }""")]
    public async Task Reactivate_WithoutAReason_Returns204_AndRecordsNoReason(string? body)
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Instructor);
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(user.Id.ToString(), admin.AccessToken, "Suspended")).StatusCode);
        var path = ActionPath(user.Id.ToString(), "reactivate");

        var response = body is null
            ? await _api.PostWithoutBodyAsync(path, admin.AccessToken)
            : await _api.PostRawJsonAsync(path, body, admin.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var stored = await _api.FindUserAsync(user.Id);
        Assert.Equal(AccountStatus.Active, stored.AccountStatus);
        Assert.Null(stored.StatusReason);
        Assert.Equal(await _api.SeedAdminIdAsync(), stored.StatusChangedById);
    }

    [Fact]
    public async Task Reactivate_WithAReasonOver500Characters_Returns400ValidationFailed_AndChangesNothing()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(user.Id.ToString(), admin.AccessToken, "Suspended")).StatusCode);
        var deactivated = await _api.FindUserAsync(user.Id);

        using var problem = await AssertProblemAsync(await ReactivateAsync(user.Id.ToString(), admin.AccessToken, new string('r', 501)),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);

        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("reason", out _));
        await AssertUnchangedAsync(deactivated);
    }

    [Fact]
    public async Task ReactivatingAnActiveAccount_Returns409AccountStatusUnchanged_AndChangesNothing()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);
        var session = await _api.LoginAsync(user);

        await AssertProblemAsync(await ReactivateAsync(user.Id.ToString(), admin.AccessToken, "Not needed"),
            HttpStatusCode.Conflict, ErrorCodes.AccountStatusUnchanged);

        await AssertUnchangedAsync(user);
        Assert.Equal(HttpStatusCode.OK, (await _api.RefreshAsync(session.RefreshToken)).StatusCode);
    }

    // ---- Targets and access (D21) ----

    public static TheoryData<string, string> ActionsOnUnmanagedTargets()
    {
        var data = new TheoryData<string, string>();
        foreach (var action in Actions)
        {
            foreach (var target in new[] { "another admin", "own account", "unknown id", "not a guid" })
                data.Add(action, target);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ActionsOnUnmanagedTargets))]
    public async Task AdminOwnOrUnknownTargets_Return404AccountNotFound_AndChangeNothing(string action, string target)
    {
        var admin = await _api.AdminLoginAsync();
        var otherAdmin = await _api.CreateUserAsync(RoleNames.Admin);
        var seedAdmin = await _api.FindUserAsync(await _api.SeedAdminIdAsync());
        var id = target switch
        {
            "another admin" => otherAdmin.Id.ToString(),
            "own account" => seedAdmin.Id.ToString(),
            "unknown id" => Guid.NewGuid().ToString(),
            _ => "not-a-guid",
        };

        await AssertProblemAsync(await SendAsync(action, id, admin.AccessToken), HttpStatusCode.NotFound, ErrorCodes.AccountNotFound);

        await AssertUnchangedAsync(otherAdmin);
        await AssertUnchangedAsync(seedAdmin);
        Assert.Equal(HttpStatusCode.OK, (await _api.GetAsync("/api/auth/me", admin.AccessToken)).StatusCode);
    }

    public static TheoryData<string, string> ActionsByNonAdmins()
    {
        var data = new TheoryData<string, string>();
        foreach (var action in Actions)
        {
            data.Add(action, RoleNames.Student);
            data.Add(action, RoleNames.Instructor);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ActionsByNonAdmins))]
    public async Task NonAdmins_Get403_AndChangeNothing(string action, string role)
    {
        var caller = await _api.CreateUserAsync(role);
        var session = await _api.LoginAsync(caller);
        var target = await _api.CreateUserAsync(RoleNames.Student);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(action, target.Id.ToString(), session.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(action, caller.Id.ToString(), session.AccessToken)).StatusCode);

        await AssertUnchangedAsync(target);
        await AssertUnchangedAsync(caller);
    }

    [Theory]
    [InlineData("password-reset")]
    [InlineData("deactivate")]
    [InlineData("reactivate")]
    public async Task WithoutAToken_Returns401TokenInvalid(string action)
    {
        var target = await _api.CreateUserAsync(RoleNames.Student);

        await AssertProblemAsync(await SendAsync(action, target.Id.ToString(), accessToken: null),
            HttpStatusCode.Unauthorized, ErrorCodes.TokenInvalid);
        await AssertUnchangedAsync(target);
    }

    // ---- Helpers ----

    private static string ActionPath(string id, string action) => $"/api/admin/accounts/{id}/{action}";

    private Task<HttpResponseMessage> SendPasswordResetAsync(string id, string accessToken) =>
        _api.PostWithoutBodyAsync(ActionPath(id, "password-reset"), accessToken);

    private async Task<int> ResetTokenCountAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().PasswordResetTokens.CountAsync(t => t.UserId == userId, Ct);
    }

    private static string TokenFrom(string body) => Uri.UnescapeDataString(LinkToken().Match(body).Groups[1].Value);

    private Task<HttpResponseMessage> DeactivateAsync(string id, string accessToken, string? reason) =>
        _api.PostJsonAsync(ActionPath(id, "deactivate"), new { reason }, accessToken);

    private Task<HttpResponseMessage> ReactivateAsync(string id, string accessToken, string? reason = null) =>
        _api.PostJsonAsync(ActionPath(id, "reactivate"), new { reason }, accessToken);

    // Each action with a request that would succeed on a manageable target.
    private Task<HttpResponseMessage> SendAsync(string action, string id, string? accessToken) => action switch
    {
        "password-reset" => _api.PostWithoutBodyAsync(ActionPath(id, action), accessToken),
        "deactivate" => _api.PostJsonAsync(ActionPath(id, action), new { reason = "Testing" }, accessToken),
        _ => _api.PostWithoutBodyAsync(ActionPath(id, action), accessToken),
    };

    // The account, its credentials, its status record and its sessions are exactly as they were, and no reset link was
    // created for it (no reset token, no email).
    private async Task AssertUnchangedAsync(ApplicationUser before)
    {
        if (before.Email is { } address && !factory.Emails.To(address).Any())
            Assert.Equal(0, await ResetTokenCountAsync(before.Id));
        var stored = await _api.FindUserAsync(before.Id);
        Assert.Equal(before.SecurityStamp, stored.SecurityStamp);
        Assert.Equal(before.PasswordHash, stored.PasswordHash);
        Assert.Equal(before.AccountStatus, stored.AccountStatus);
        Assert.Equal(before.MustChangePassword, stored.MustChangePassword);
        Assert.Equal(before.TemporaryPasswordExpiresAt, stored.TemporaryPasswordExpiresAt);
        Assert.Equal(before.StatusChangedAt, stored.StatusChangedAt);
        Assert.Equal(before.StatusChangedById, stored.StatusChangedById);
        Assert.Equal(before.StatusReason, stored.StatusReason);
        Assert.DoesNotContain(await _api.TokensOfUserAsync(before.Id), t =>
            t.RevokedReason is RefreshTokenRevocationReasons.TemporaryPasswordIssued
                or RefreshTokenRevocationReasons.AccountDeactivated
                or RefreshTokenRevocationReasons.AccountReactivated);
    }

    [GeneratedRegex(@"/reset-password\?token=([A-Za-z0-9_\-%]+)")]
    private static partial Regex LinkToken();
}
