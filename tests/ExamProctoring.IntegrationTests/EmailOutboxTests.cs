using System.Net;
using System.Net.Mail;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Email;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Phase 8: the database email outbox. Emails are saved with the change that caused them (encrypted), and the outbox
// processor sends them with retries. The test host has no background worker, so each test runs the processor itself,
// against FakeEmailSender instead of a mail server. No real email is sent by these tests.
[Collection(ApiCollection.Name)]
public sealed class EmailOutboxTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ForgotPassword_StoresTheEmailEncrypted_WithItsToken_ThenTheProcessorSendsIt_AndErasesTheBody()
    {
        var user = await _api.CreateUserAsync(RoleNames.Student);

        Assert.Equal(HttpStatusCode.OK, (await _api.PostJsonAsync("/api/auth/forgot-password", new { email = user.Email })).StatusCode);

        var queued = Assert.Single(factory.Emails.To(user.Email!));
        var token = LinkToken(queued.TextBody);
        var row = await SingleRowAsync(user.Email!);
        Assert.Equal(EmailOutboxStatus.Pending, row.Status);
        Assert.Equal(EmailKinds.PasswordReset, row.Kind);
        Assert.Equal("Examora: reset your password", row.Subject);
        Assert.Equal(0, row.Attempts);
        Assert.NotNull(row.ProtectedBody);
        Assert.DoesNotContain(token, row.ProtectedBody);
        Assert.DoesNotContain("reset-password", row.ProtectedBody);
        Assert.DoesNotContain(user.FullName, row.ProtectedBody);
        // The token row and the email row were saved together.
        await using (var scope = factory.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().PasswordResetTokens
                .AnyAsync(t => t.UserId == user.Id && t.TokenHash == ExamProctoring.Application.Common.TokenHashing.Sha256Hex(token), Ct));

        await ProcessAsync();

        var sent = Assert.Single(factory.EmailSender.SentTo(user.Email!));
        Assert.Equal(queued.TextBody, sent.TextBody);
        Assert.Equal(queued.HtmlBody, sent.HtmlBody);
        Assert.Equal(EmailKinds.PasswordReset, sent.Kind);
        row = await SingleRowAsync(user.Email!);
        Assert.Equal(EmailOutboxStatus.Sent, row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.CompletedAt);
        Assert.Null(row.ProtectedBody);
        Assert.Null(row.LockedUntil);
        Assert.Null(row.LastError);

        // Processing again sends nothing more.
        await ProcessAsync();
        Assert.Single(factory.EmailSender.SentTo(user.Email!));
    }

    [Fact]
    public async Task AFailedSend_IsRetriedWithADoublingDelay_ThenMarkedFailed_AndTheBodyErased()
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("Email:Outbox:MaxAttempts", "3"));
        var address = UniqueAddress();
        var start = DateTimeOffset.UtcNow.AddSeconds(1);
        await EnqueueAsync(host, new EmailMessage(address, "Subject", "Body"), start);

        factory.EmailSender.FailWith = new SmtpException("The mail server echoed someone@example.com");
        try
        {
            using (factory.Clock.FreezeAt(start))
                await ProcessAsync(host);
            var row = await SingleRowAsync(address);
            Assert.Equal(EmailOutboxStatus.Pending, row.Status);
            Assert.Equal(1, row.Attempts);
            Assert.Equal(start.AddSeconds(30), row.NextAttemptAt);
            Assert.Equal(nameof(SmtpException), row.LastError);
            Assert.Null(row.LockedUntil);
            Assert.NotNull(row.ProtectedBody);

            // Not due yet: nothing happens.
            using (factory.Clock.FreezeAt(start.AddSeconds(29)))
                await ProcessAsync(host);
            Assert.Equal(1, (await SingleRowAsync(address)).Attempts);

            using (factory.Clock.FreezeAt(start.AddSeconds(30)))
                await ProcessAsync(host);
            row = await SingleRowAsync(address);
            Assert.Equal(2, row.Attempts);
            Assert.Equal(start.AddSeconds(90), row.NextAttemptAt);

            // The third attempt is the last (MaxAttempts 3).
            using (factory.Clock.FreezeAt(start.AddSeconds(90)))
                await ProcessAsync(host);
            row = await SingleRowAsync(address);
            Assert.Equal(EmailOutboxStatus.Failed, row.Status);
            Assert.Equal(3, row.Attempts);
            Assert.Equal(start.AddSeconds(90), row.CompletedAt);
            Assert.Null(row.ProtectedBody);
            Assert.Equal(nameof(SmtpException), row.LastError);
        }
        finally
        {
            factory.EmailSender.FailWith = null;
        }

        // A mail server that works again does not bring a failed email back.
        await ProcessAsync(host);
        Assert.Empty(factory.EmailSender.SentTo(address));
    }

    [Fact]
    public async Task WithEmailDisabled_QueuedEmailsAreSkipped_NotSent_AndTheirBodyErased()
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("Email:Mode", "Disabled"));
        var address = UniqueAddress();
        await EnqueueAsync(host, new EmailMessage(address, "Subject", "Secret body"), DateTimeOffset.UtcNow);

        await ProcessAsync(host);

        var row = await SingleRowAsync(address);
        Assert.Equal(EmailOutboxStatus.Skipped, row.Status);
        Assert.Equal(EmailOutboxProcessor.DisabledCode, row.LastError);
        Assert.Null(row.ProtectedBody);
        Assert.Empty(factory.EmailSender.SentTo(address));

        // Turning email on later does not send it.
        await ProcessAsync();
        Assert.Empty(factory.EmailSender.SentTo(address));
    }

    [Fact]
    public async Task AnEmailThatExpiredBeforeItCouldBeSent_IsSkipped()
    {
        var address = UniqueAddress();
        var now = DateTimeOffset.UtcNow.AddSeconds(1);
        await EnqueueAsync(factory, new EmailMessage(address, "Subject", "Body", ExpiresAt: now.AddMinutes(30)), now);

        using (factory.Clock.FreezeAt(now.AddMinutes(30)))
            await ProcessAsync();

        var row = await SingleRowAsync(address);
        Assert.Equal(EmailOutboxStatus.Skipped, row.Status);
        Assert.Equal(EmailOutboxProcessor.ExpiredCode, row.LastError);
        Assert.Null(row.ProtectedBody);
        Assert.Empty(factory.EmailSender.SentTo(address));
    }

    [Fact]
    public async Task ABodyThatCannotBeDecrypted_IsMarkedFailed_WithoutRetrying()
    {
        var address = UniqueAddress();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.EmailOutbox.Add(new EmailOutboxMessage
            {
                Id = Guid.NewGuid(), Kind = EmailKinds.General, ToAddress = address, Subject = "Subject", ProtectedBody = "not-a-protected-payload",
                Status = EmailOutboxStatus.Pending, CreatedAt = now, NextAttemptAt = now,
            });
            await db.SaveChangesAsync(Ct);
        }

        await ProcessAsync();

        var row = await SingleRowAsync(address);
        Assert.Equal(EmailOutboxStatus.Failed, row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Equal("CryptographicException", row.LastError);
        Assert.Null(row.ProtectedBody);
        Assert.Empty(factory.EmailSender.SentTo(address));
    }

    [Fact]
    public async Task TwoProcessorsAtOnce_SendEachEmailExactlyOnce()
    {
        var addresses = Enumerable.Range(0, 12).Select(_ => UniqueAddress()).ToList();
        var now = DateTimeOffset.UtcNow;
        foreach (var address in addresses)
            await EnqueueAsync(factory, new EmailMessage(address, "Subject", "Body"), now);

        await Task.WhenAll(ProcessAsync(), ProcessAsync(), ProcessAsync());

        foreach (var address in addresses)
        {
            Assert.Single(factory.EmailSender.SentTo(address));
            var row = await SingleRowAsync(address);
            Assert.Equal(EmailOutboxStatus.Sent, row.Status);
            Assert.Equal(1, row.Attempts);
        }
    }

    [Fact]
    public async Task FinishedEmails_AreDeletedAfterTheRetentionPeriod_PendingOnesAreKept()
    {
        var sentAddress = UniqueAddress();
        var pendingAddress = UniqueAddress();
        var now = DateTimeOffset.UtcNow.AddSeconds(1);
        await EnqueueAsync(factory, new EmailMessage(sentAddress, "Subject", "Body"), now);
        using (factory.Clock.FreezeAt(now))
            await ProcessAsync();
        Assert.Equal(EmailOutboxStatus.Sent, (await SingleRowAsync(sentAddress)).Status);

        // Due only in 40 days, so still Pending when the clean-up runs.
        await EnqueueAsync(factory, new EmailMessage(pendingAddress, "Subject", "Body"), now.AddDays(40));

        using (factory.Clock.FreezeAt(now.AddDays(30).AddMinutes(-1)))
            await ProcessAsync();
        Assert.NotNull(await RowOrNullAsync(sentAddress));

        using (factory.Clock.FreezeAt(now.AddDays(30).AddMinutes(1)))
            await ProcessAsync();
        Assert.Null(await RowOrNullAsync(sentAddress));
        Assert.Equal(EmailOutboxStatus.Pending, (await SingleRowAsync(pendingAddress)).Status);

        // Tidy up the far-future row so later tests never meet it.
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().EmailOutbox.Where(m => m.ToAddress == pendingAddress).ExecuteDeleteAsync(Ct);
    }

    [Fact]
    public async Task AnEmailIsNotSaved_WhenTheChangeThatQueuedItIsNotSaved()
    {
        var address = UniqueAddress();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IEmailQueue>().Enqueue(new EmailMessage(address, "Subject", "Body"));
            // No SaveChangesAsync: the caller's change failed or was rolled back.
        }

        Assert.Null(await RowOrNullAsync(address));
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    [InlineData(7, 1920)]
    [InlineData(8, 3600)]
    [InlineData(40, 3600)]
    public void RetryDelay_StartsAtTheBaseDelay_DoublesEachTime_AndIsCappedAtOneHour(int attempts, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), EmailOutboxProcessor.RetryDelay(attempts, new EmailOutboxSettings()));

    [Theory]
    [InlineData("Email:Outbox:MaxAttempts", "0")]
    [InlineData("Email:Outbox:PollSeconds", "0")]
    [InlineData("Email:Outbox:RetentionDays", "0")]
    [InlineData("Email:Outbox:LockSeconds", "5")]
    public void InvalidOutboxSettings_PreventStartup(string key, string value)
    {
        using var host = factory.WithWebHostBuilder(builder => builder.UseSetting(key, value));

        var exception = Record.Exception(() => host.Services);

        Assert.NotNull(exception);
        Assert.Contains("Email:Outbox settings are out of range.", AllMessages(exception));
    }

    // ---- Helpers ----

    private static string UniqueAddress() => $"outbox.{Guid.NewGuid():N}@example.com";

    private Task ProcessAsync() => ProcessAsync(factory);

    private static async Task ProcessAsync(WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().ProcessDueAsync(500, Ct);
    }

    // Queues an email through the real outbox queue, due at the given time, and saves it.
    private async Task EnqueueAsync(WebApplicationFactory<Program> host, EmailMessage message, DateTimeOffset at)
    {
        await using var scope = host.Services.CreateAsyncScope();
        using (factory.Clock.FreezeAt(at))
            scope.ServiceProvider.GetRequiredService<IEmailQueue>().Enqueue(message);
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
    }

    private async Task<EmailOutboxMessage?> RowOrNullAsync(string address)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().EmailOutbox.AsNoTracking()
            .SingleOrDefaultAsync(m => m.ToAddress == address, Ct);
    }

    private async Task<EmailOutboxMessage> SingleRowAsync(string address) =>
        await RowOrNullAsync(address) ?? throw new Xunit.Sdk.XunitException($"No outbox row for {address}.");

    private static string LinkToken(string body) =>
        Uri.UnescapeDataString(System.Text.RegularExpressions.Regex.Match(body, @"/reset-password\?token=([A-Za-z0-9_\-%]+)").Groups[1].Value);

    private static string AllMessages(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is AggregateException aggregate)
                messages.AddRange(aggregate.InnerExceptions.Select(e => e.Message));
        }

        return string.Join(Environment.NewLine, messages);
    }
}
