using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Email;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Phase 10 (TL-A, A3–A8, K1): instructor activation by an emailed single-use link, resending it, courses chosen at
// creation, and the pending state in the account list and the admin dashboard.
[Collection(ApiCollection.Name)]
public sealed class InstructorActivationTests(ApiFactory factory)
{
    private const string CreatePath = "/api/admin/instructors";
    private const string NewPassword = "Newpassw0rd";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Activation ----

    [Fact]
    public async Task Activate_SetsThePassword_MakesTheAccountActive_AndTheLinkWorksOnce()
    {
        var (id, email) = await CreateAsync();
        var token = ActivationLinks.LatestToken(factory, email);

        var now = DateTimeOffset.UtcNow.AddSeconds(1);
        HttpResponseMessage response;
        using (factory.Clock.FreezeAt(now))
            response = await ActivationLinks.ActivateAsync(_api, token, NewPassword);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var stored = await _api.FindUserAsync(id);
        Assert.Equal(AccountStatus.Active, stored.AccountStatus);
        Assert.True(stored.EmailConfirmed);
        Assert.Equal(now, stored.PasswordChangedAt);
        Assert.Equal(id, stored.StatusChangedById);
        Assert.NotNull(stored.PasswordHash);
        Assert.Contains(AuditActions.ActivateAccount, await AuditActionsAsync(id));

        // Single use.
        await AssertProblemAsync(await ActivationLinks.ActivateAsync(_api, token, "Otherpassw0rd"),
            HttpStatusCode.BadRequest, ErrorCodes.ActivationTokenInvalid);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostLoginAsync(email, NewPassword)).StatusCode);
        await AssertProblemAsync(await _api.PostLoginAsync(email, "Otherpassw0rd"), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);

        // The token's hash is stored, never the token.
        await using var scope = factory.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AccountActivationTokens.AsNoTracking()
            .Where(t => t.UserId == id).ToListAsync(Ct);
        var row = Assert.Single(rows);
        Assert.NotEqual(token, row.TokenHash);
        Assert.Equal(64, row.TokenHash.Length);
        Assert.NotNull(row.UsedAt);
    }

    [Theory]
    [InlineData("short1A")]
    [InlineData("nodigitsatall")]
    public async Task Activate_WithAWeakPassword_Returns400_AndTheLinkStillWorks(string weak)
    {
        var (id, email) = await CreateAsync();
        var token = ActivationLinks.LatestToken(factory, email);

        using (var problem = await AssertProblemAsync(await ActivationLinks.ActivateAsync(_api, token, weak), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("newPassword", out _));
        Assert.Equal(AccountStatus.PendingActivation, (await _api.FindUserAsync(id)).AccountStatus);

        Assert.Equal(HttpStatusCode.NoContent, (await ActivationLinks.ActivateAsync(_api, token, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Activate_WithMismatchedOrMissingFields_Returns400()
    {
        var (_, email) = await CreateAsync();
        var token = ActivationLinks.LatestToken(factory, email);

        await AssertProblemAsync(await _api.PostJsonAsync(ActivationLinks.ActivatePath, new { token, newPassword = NewPassword, confirmPassword = "Different1x" }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        await AssertProblemAsync(await _api.PostJsonAsync(ActivationLinks.ActivatePath, new { newPassword = NewPassword, confirmPassword = NewPassword }),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        await AssertProblemAsync(await ActivationLinks.ActivateAsync(_api, "not-a-real-token-" + Guid.NewGuid().ToString("N"), NewPassword),
            HttpStatusCode.BadRequest, ErrorCodes.ActivationTokenInvalid);
    }

    [Fact]
    public async Task PendingAccount_Login_IsRefused_AndForgotPassword_SendsNoEmail()
    {
        var (_, email) = await CreateAsync();
        var before = factory.Emails.To(email).Count;

        await AssertProblemAsync(await _api.PostLoginAsync(email, NewPassword), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostJsonAsync("/api/auth/forgot-password", new { email })).StatusCode);
        Assert.Equal(before, factory.Emails.To(email).Count);
    }

    [Fact]
    public async Task ConcurrentActivations_WithTheSameToken_ExactlyOneSucceeds_AndSetsItsPassword()
    {
        var (id, email) = await CreateAsync();
        var token = ActivationLinks.LatestToken(factory, email);
        // Five, so the four wrong logins below stay under the lockout threshold (5).
        var passwords = Enumerable.Range(1, 5).Select(i => $"Concurrent{i}Pass").ToArray();

        var responses = await Task.WhenAll(passwords.Select(password => ActivationLinks.ActivateAsync(_api, token, password)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.NoContent);
        foreach (var refused in responses.Where(r => r.StatusCode != HttpStatusCode.NoContent))
            await AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ActivationTokenInvalid);
        var winner = passwords[Array.FindIndex(responses, r => r.StatusCode == HttpStatusCode.NoContent)];

        // The token, the password, the confirmed email and the Active status were stored together, once.
        var stored = await _api.FindUserAsync(id);
        Assert.Equal(AccountStatus.Active, stored.AccountStatus);
        Assert.True(stored.EmailConfirmed);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostLoginAsync(email, winner)).StatusCode);
        foreach (var loser in passwords.Where(p => p != winner))
            await AssertProblemAsync(await _api.PostLoginAsync(email, loser), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);
        Assert.Single(await AuditActionsAsync(id), a => a == AuditActions.ActivateAccount);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().AccountActivationTokens.AnyAsync(t => t.UserId == id && t.UsedAt == null, Ct));
    }

    [Fact]
    public async Task AFailedActivationEmail_LeavesTheAccountPending_AndTheOutboxRetriesIt()
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(1);
        Guid id;
        string email;
        using (factory.Clock.FreezeAt(start))
            (id, email) = await CreateAsync();
        var row = await OutboxRowAsync(email);
        Assert.Equal(EmailKinds.InstructorActivation, row.Kind);

        factory.EmailSender.FailWith = new SmtpException("The mail server is down");
        try
        {
            using (factory.Clock.FreezeAt(start))
                await ProcessOutboxAsync();
            row = await OutboxRowAsync(email);
            Assert.Equal(EmailOutboxStatus.Pending, row.Status);
            Assert.Equal(1, row.Attempts);
            Assert.Empty(factory.EmailSender.SentTo(email));
            Assert.Equal(AccountStatus.PendingActivation, (await _api.FindUserAsync(id)).AccountStatus);
        }
        finally
        {
            factory.EmailSender.FailWith = null;
        }

        // The retry sends it; its link activates the account.
        using (factory.Clock.FreezeAt(start.AddMinutes(5)))
            await ProcessOutboxAsync();
        Assert.Equal(EmailOutboxStatus.Sent, (await OutboxRowAsync(email)).Status);
        var sent = Assert.Single(factory.EmailSender.SentTo(email));
        Assert.Equal(HttpStatusCode.NoContent, (await ActivationLinks.ActivateAsync(_api, ActivationLinks.TokenFrom(sent.TextBody), NewPassword)).StatusCode);
        Assert.Equal(AccountStatus.Active, (await _api.FindUserAsync(id)).AccountStatus);
    }

    [Fact]
    public async Task TheTokenAndThePassword_NeverAppearInResponsesOrLogs()
    {
        var capture = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
        {
            logging.AddProvider(capture);
            logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace);
        }));
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);
        var email = UniqueEmail();
        var bodies = new List<string>();

        var created = await client.PostAsJsonAsync(CreatePath, new { fullName = "Logged Instructor", email }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        bodies.Add(await created.Content.ReadAsStringAsync(Ct));
        var id = JsonDocument.Parse(bodies[0]).RootElement.GetProperty("id").GetGuid();
        var resent = await client.PostAsync($"/api/admin/instructors/{id}/activation-email", null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, resent.StatusCode);
        bodies.Add(await resent.Content.ReadAsStringAsync(Ct));
        var oldToken = ActivationLinks.TokenFrom(factory.Emails.To(email)[0].TextBody);
        var token = ActivationLinks.LatestToken(factory, email);

        var anonymous = host.CreateClient();
        var refused = await anonymous.PostAsJsonAsync(ActivationLinks.ActivatePath, new { token = oldToken, newPassword = NewPassword, confirmPassword = NewPassword }, Ct);
        bodies.Add(await refused.Content.ReadAsStringAsync(Ct));
        var weak = await anonymous.PostAsJsonAsync(ActivationLinks.ActivatePath, new { token, newPassword = "weakpass", confirmPassword = "weakpass" }, Ct);
        bodies.Add(await weak.Content.ReadAsStringAsync(Ct));
        var activated = await anonymous.PostAsJsonAsync(ActivationLinks.ActivatePath, new { token, newPassword = NewPassword, confirmPassword = NewPassword }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, activated.StatusCode);
        bodies.Add(await activated.Content.ReadAsStringAsync(Ct));

        var entries = capture.Entries.ToList();
        Assert.Contains(entries, entry => entry.Contains("was activated with an emailed link", StringComparison.Ordinal));
        foreach (var secret in new[] { token, oldToken, NewPassword, "weakpass", Uri.EscapeDataString(token) })
        {
            Assert.DoesNotContain(entries, entry => entry.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(bodies, body => body.Contains(secret, StringComparison.Ordinal));
        }
    }

    // ---- Resending ----

    [Fact]
    public async Task Resend_CancelsTheOldLink_AndTheNewOneWorks()
    {
        var (id, email) = await CreateAsync();
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var oldToken = ActivationLinks.LatestToken(factory, email);

        var response = await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", admin);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        using (var json = JsonDocument.Parse(body))
            Assert.Equal(new[] { "message", "linkExpiresAt" }, json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(2, factory.Emails.To(email).Count);
        var newToken = ActivationLinks.LatestToken(factory, email);
        Assert.NotEqual(oldToken, newToken);
        Assert.DoesNotContain(newToken, body);

        await AssertProblemAsync(await ActivationLinks.ActivateAsync(_api, oldToken, NewPassword), HttpStatusCode.BadRequest, ErrorCodes.ActivationTokenInvalid);
        Assert.Equal(HttpStatusCode.NoContent, (await ActivationLinks.ActivateAsync(_api, newToken, NewPassword)).StatusCode);
        Assert.Contains(AuditActions.SendActivationEmail, await AuditActionsAsync(id));
    }

    [Fact]
    public async Task Resend_IsLimitedPerHour()
    {
        var (id, email) = await CreateAsync();
        var admin = (await _api.AdminLoginAsync()).AccessToken;

        // The creation email counts: two more are allowed by the default limit of 3 per hour.
        Assert.Equal(HttpStatusCode.Accepted, (await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", admin)).StatusCode);
        await AssertProblemAsync(await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", admin),
            (HttpStatusCode)429, ErrorCodes.ActivationEmailLimit);
        Assert.Equal(3, factory.Emails.To(email).Count);

        using (factory.Clock.Advance(TimeSpan.FromMinutes(61)))
            Assert.Equal(HttpStatusCode.Accepted, (await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", admin)).StatusCode);
    }

    [Fact]
    public async Task Resend_ToAnActiveInstructor_Is409_AndToAStudent_Is404()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var active = await _api.CreateUserAsync(RoleNames.Instructor);
        var student = await _api.CreateUserAsync(RoleNames.Student);

        await AssertProblemAsync(await _api.PostWithoutBodyAsync($"/api/admin/instructors/{active.Id}/activation-email", admin),
            HttpStatusCode.Conflict, ErrorCodes.AccountNotPending);
        await AssertProblemAsync(await _api.PostWithoutBodyAsync($"/api/admin/instructors/{student.Id}/activation-email", admin),
            HttpStatusCode.NotFound, ErrorCodes.AccountNotFound);
        Assert.Empty(factory.Emails.To(active.Email!));
        Assert.Empty(factory.Emails.To(student.Email!));
    }

    [Fact]
    public async Task Resend_ByANonAdmin_Is403()
    {
        var (id, _) = await CreateAsync();
        var instructor = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;

        Assert.Equal(HttpStatusCode.Forbidden, (await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", instructor)).StatusCode);
    }

    // ---- Deactivation and reactivation ----

    [Fact]
    public async Task Deactivating_APendingAccount_CancelsItsLink_AndReactivating_ReturnsItToPendingActivation()
    {
        var (id, email) = await CreateAsync();
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var token = ActivationLinks.LatestToken(factory, email);

        Assert.Equal(HttpStatusCode.NoContent, (await _api.PostJsonAsync($"/api/admin/accounts/{id}/deactivate", new { reason = "Testing" }, admin)).StatusCode);
        Assert.Equal(AccountStatus.Deactivated, (await _api.FindUserAsync(id)).AccountStatus);
        await AssertProblemAsync(await ActivationLinks.ActivateAsync(_api, token, NewPassword), HttpStatusCode.BadRequest, ErrorCodes.ActivationTokenInvalid);
        await AssertProblemAsync(await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", admin),
            HttpStatusCode.Conflict, ErrorCodes.AccountNotPending);

        // Reactivation cannot skip activation: the account has no password yet.
        Assert.Equal(HttpStatusCode.NoContent, (await _api.PostJsonAsync($"/api/admin/accounts/{id}/reactivate", new { reason = "Testing" }, admin)).StatusCode);
        Assert.Equal(AccountStatus.PendingActivation, (await _api.FindUserAsync(id)).AccountStatus);
        Assert.Equal(HttpStatusCode.Accepted, (await _api.PostWithoutBodyAsync($"/api/admin/instructors/{id}/activation-email", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await ActivationLinks.ActivateAsync(_api, ActivationLinks.LatestToken(factory, email), NewPassword)).StatusCode);
    }

    [Fact]
    public async Task AdminPasswordResetEmail_ToAPendingAccount_Is409()
    {
        var (id, email) = await CreateAsync();
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var before = factory.Emails.To(email).Count;

        await AssertProblemAsync(await _api.PostWithoutBodyAsync($"/api/admin/accounts/{id}/password-reset", admin),
            HttpStatusCode.Conflict, ErrorCodes.AccountNotActive);
        Assert.Equal(before, factory.Emails.To(email).Count);
    }

    // ---- List and dashboard ----

    [Fact]
    public async Task AccountList_FiltersPendingActivation_AndTheDashboardCountsIt()
    {
        var (id, email) = await CreateAsync();
        var admin = (await _api.AdminLoginAsync()).AccessToken;

        var list = await _api.GetAsync($"/api/admin/accounts?role=Instructor&status=PendingActivation&search={Uri.EscapeDataString(email)}", admin);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using (var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct)))
        {
            var row = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(id, row.GetProperty("id").GetGuid());
            Assert.Equal("PendingActivation", row.GetProperty("accountStatus").GetString());
        }

        using (var json = JsonDocument.Parse(await (await _api.GetAsync("/api/admin/dashboard", admin)).Content.ReadAsStringAsync(Ct)))
        {
            var instructors = json.RootElement.GetProperty("users").EnumerateArray().Single(r => r.GetProperty("role").GetString() == RoleNames.Instructor);
            var pending = instructors.GetProperty("pendingActivation").GetInt32();
            Assert.True(pending >= 1);
            Assert.Equal(instructors.GetProperty("total").GetInt32(),
                instructors.GetProperty("active").GetInt32() + instructors.GetProperty("deactivated").GetInt32() + pending);
        }
    }

    // ---- Courses at creation ----

    [Fact]
    public async Task CoursesChosenAtCreation_AddTheInstructor_AndMakeThemResponsibleForCoursesWithoutOne()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var empty = await CreateCourseAsync(admin);
        var other = await _api.CreateUserAsync(RoleNames.Instructor);
        var taught = await CreateCourseAsync(admin, other.Id);

        var email = UniqueEmail();
        var response = await _api.PostJsonAsync(CreatePath, new { fullName = "Course Instructor", email, courseIds = new[] { empty.ToString(), taught.ToString(), empty.ToString() } }, admin);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var id = json.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(new[] { empty, taught }.Order(), json.RootElement.GetProperty("courseIds").EnumerateArray().Select(e => e.GetGuid()).Order());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.SubjectInstructors.AnyAsync(x => x.SubjectId == empty && x.InstructorId == id, Ct));
        Assert.True(await db.SubjectInstructors.AnyAsync(x => x.SubjectId == taught && x.InstructorId == id, Ct));
        // The empty course gets the new instructor as responsible; the taught one keeps its own.
        Assert.Equal(id, (await db.Subjects.AsNoTracking().SingleAsync(s => s.Id == empty, Ct)).ResponsibleInstructorId);
        Assert.Equal(other.Id, (await db.Subjects.AsNoTracking().SingleAsync(s => s.Id == taught, Ct)).ResponsibleInstructorId);
    }

    [Fact]
    public async Task UnknownOrArchivedCourses_AtCreation_AreRefused_AndCreateNothing()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var archived = await CreateCourseAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostWithoutBodyAsync($"/api/admin/subjects/{archived}/archive", admin)).StatusCode);

        var unknownEmail = UniqueEmail();
        using (var problem = await AssertProblemAsync(
            await _api.PostJsonAsync(CreatePath, new { fullName = "Unknown Course", email = unknownEmail, courseIds = new[] { Guid.NewGuid().ToString() } }, admin),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("courseIds", out _));
        await AssertProblemAsync(
            await _api.PostJsonAsync(CreatePath, new { fullName = "Not An Id", email = UniqueEmail(), courseIds = new[] { "nope" } }, admin),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);

        var archivedEmail = UniqueEmail();
        await AssertProblemAsync(
            await _api.PostJsonAsync(CreatePath, new { fullName = "Archived Course", email = archivedEmail, courseIds = new[] { archived.ToString() } }, admin),
            HttpStatusCode.Conflict, ErrorCodes.SubjectArchived);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Users.AnyAsync(u => u.Email == unknownEmail || u.Email == archivedEmail, Ct));
        Assert.Empty(factory.Emails.To(unknownEmail));
        Assert.Empty(factory.Emails.To(archivedEmail));
    }

    // ---- Helpers ----

    private async Task<(Guid Id, string Email)> CreateAsync()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var email = UniqueEmail();
        var response = await _api.PostJsonAsync(CreatePath, new { fullName = "Pending Instructor", email }, admin);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return (json.RootElement.GetProperty("id").GetGuid(), email);
    }

    private async Task<Guid> CreateCourseAsync(string admin, Guid? instructorId = null)
    {
        var created = await _api.PostJsonAsync("/api/admin/subjects", new { name = $"Course {Guid.NewGuid():N}" }, admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        var id = json.RootElement.GetProperty("id").GetGuid();
        if (instructorId is { } instructor)
            Assert.Equal(HttpStatusCode.OK, (await _api.PostJsonAsync($"/api/admin/subjects/{id}/instructors", new { userIds = new[] { instructor } }, admin)).StatusCode);
        return id;
    }

    private async Task<List<string>> AuditActionsAsync(Guid accountId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var target = accountId.ToString();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLog.AsNoTracking()
            .Where(a => a.TargetType == "account" && a.TargetId == target).Select(a => a.Action).ToListAsync(Ct);
    }

    private async Task<EmailOutboxMessage> OutboxRowAsync(string address)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().EmailOutbox.AsNoTracking().SingleAsync(m => m.ToAddress == address, Ct);
    }

    private async Task ProcessOutboxAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().ProcessDueAsync(500, Ct);
    }

    private static string UniqueEmail() => $"pending.{Guid.NewGuid():N}@example.com";
}
