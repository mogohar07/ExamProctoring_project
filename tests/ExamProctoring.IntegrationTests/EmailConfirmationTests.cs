using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// U-9 (Phase 11): a self-registered student confirms their email with a single-use, time-limited link. Only a confirmed
// university email lets a per-course import link the account to its Academic ID.
[Collection(ApiCollection.Name)]
public sealed partial class EmailConfirmationTests(ApiFactory factory)
{
    private const string ConfirmPath = "/api/auth/confirm-email";
    private const string ResendPath = "/api/auth/confirm-email/resend";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SignUp_QueuesALink_AndTheLinkConfirmsTheEmailOnce()
    {
        var (email, session) = await SignUpAsync();

        var sent = Assert.Single(factory.Emails.To(email));
        Assert.Equal(EmailKinds.EmailConfirmation, sent.Kind);
        Assert.False(await EmailConfirmedAsync(session));

        var token = TokenFrom(sent.TextBody);
        Assert.Equal(HttpStatusCode.NoContent, (await _api.PostJsonAsync(ConfirmPath, new { token })).StatusCode);
        Assert.True(await EmailConfirmedAsync(session));

        using (await AssertProblemAsync(await _api.PostJsonAsync(ConfirmPath, new { token }), HttpStatusCode.BadRequest, ErrorCodes.EmailConfirmationTokenInvalid)) { }
        using (await AssertProblemAsync(await _api.PostJsonAsync(ConfirmPath, new { token = "not-a-token" }), HttpStatusCode.BadRequest, ErrorCodes.EmailConfirmationTokenInvalid)) { }
        using (await AssertProblemAsync(await _api.PostJsonAsync(ConfirmPath, new { token = "" }), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await _api.PostWithoutBodyAsync(ResendPath, session.AccessToken), HttpStatusCode.Conflict, ErrorCodes.EmailAlreadyConfirmed)) { }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var userId = (await db.Users.AsNoTracking().SingleAsync(u => u.NormalizedEmail == email.ToUpperInvariant(), Ct)).Id;
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.ConfirmEmail && a.TargetId == userId.ToString(), Ct));
        var stored = await db.EmailConfirmationTokens.AsNoTracking().SingleAsync(t => t.UserId == userId, Ct);
        Assert.NotEqual(token, stored.TokenHash);
        Assert.NotNull(stored.UsedAt);
    }

    [Fact]
    public async Task AnExpiredLink_IsRefused_AndANewOneWorks_WhileOlderLinksStop()
    {
        var start = DateTimeOffset.UtcNow;
        string email;
        Session session;
        using (factory.Clock.FreezeAt(start))
            (email, session) = await SignUpAsync();
        var first = TokenFrom(factory.Emails.To(email)[0].TextBody);

        using (factory.Clock.FreezeAt(start.AddHours(73)))
        {
            using (await AssertProblemAsync(await _api.PostJsonAsync(ConfirmPath, new { token = first }), HttpStatusCode.BadRequest, ErrorCodes.EmailConfirmationTokenExpired)) { }

            Assert.Equal(HttpStatusCode.NoContent, (await _api.PostWithoutBodyAsync(ResendPath, session.AccessToken)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await _api.PostWithoutBodyAsync(ResendPath, session.AccessToken)).StatusCode);
            var emails = factory.Emails.To(email);
            Assert.Equal(3, emails.Count);
            var older = TokenFrom(emails[1].TextBody);
            var newest = TokenFrom(emails[2].TextBody);

            using (await AssertProblemAsync(await _api.PostJsonAsync(ConfirmPath, new { token = older }), HttpStatusCode.BadRequest, ErrorCodes.EmailConfirmationTokenInvalid)) { }
            Assert.Equal(HttpStatusCode.NoContent, (await _api.PostJsonAsync(ConfirmPath, new { token = newest })).StatusCode);
        }
    }

    [Fact]
    public async Task Resend_IsLimitedPerHour_AndNeedsASignedInAccount()
    {
        var (email, session) = await SignUpAsync();

        // The sign-up email counts: two more are allowed in the hour (AccountActivation:MaxEmailsPerHour = 3).
        Assert.Equal(HttpStatusCode.NoContent, (await _api.PostWithoutBodyAsync(ResendPath, session.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _api.PostWithoutBodyAsync(ResendPath, session.AccessToken)).StatusCode);
        using (await AssertProblemAsync(await _api.PostWithoutBodyAsync(ResendPath, session.AccessToken), HttpStatusCode.TooManyRequests, ErrorCodes.EmailConfirmationLimit)) { }
        Assert.Equal(3, factory.Emails.To(email).Count);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.PostWithoutBodyAsync(ResendPath)).StatusCode);
    }

    [Fact]
    public async Task TheTokenNeverAppearsInResponses()
    {
        var (email, session) = await SignUpAsync();
        var token = TokenFrom(factory.Emails.To(email)[0].TextBody);

        var me = await (await _api.GetAsync("/api/auth/me", session.AccessToken)).Content.ReadAsStringAsync(Ct);
        var confirmed = await _api.PostJsonAsync(ConfirmPath, new { token });

        Assert.DoesNotContain(token, me);
        Assert.Equal(string.Empty, await confirmed.Content.ReadAsStringAsync(Ct));
    }

    private async Task<(string Email, Session Session)> SignUpAsync()
    {
        var email = $"signup.{Guid.NewGuid():N}@example.com";
        var registered = await _api.PostJsonAsync("/api/auth/register", new { fullName = "Self Registered", email, password = Password, confirmPassword = Password });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var login = await _api.PostLoginAsync(email, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (email, await SessionFromAsync(login));
    }

    private async Task<bool> EmailConfirmedAsync(Session session)
    {
        using var json = JsonDocument.Parse(await (await _api.GetAsync("/api/auth/me", session.AccessToken)).Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("emailConfirmed").GetBoolean();
    }

    private static string TokenFrom(string body) => Uri.UnescapeDataString(LinkToken().Match(body).Groups[1].Value);

    [GeneratedRegex(@"/confirm-email\?token=([A-Za-z0-9_\-%]+)")]
    private static partial Regex LinkToken();
}
