using System.Net;
using System.Security.Cryptography;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Infrastructure;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ExamProctoring.IntegrationTests;

// Hosts the API in memory against a dedicated test database that is recreated for each test run (§4.5).
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    // Requests carrying this header use its value as the caller's IP address (for rate-limit tests).
    // Without it, every request gets a new address, so per-IP limits never interfere with other tests.
    public const string ClientIpHeader = "X-Test-Client-IP";

    public const string WebOrigin = "http://localhost:5173";

    // Local Windows authentication, no password. Override with EXAMPROCTORING_TEST_CONNECTION if needed.
    internal static readonly string TestConnectionString =
        Environment.GetEnvironmentVariable("EXAMPROCTORING_TEST_CONNECTION")
        ?? "Server=localhost;Database=ExamProctoring_Tests;Trusted_Connection=True;TrustServerCertificate=True";

    // A random JWT signing key for this test run: no key in source or configuration files, and the same key
    // for token creation and validation within the run. It replaces the developer's User Secrets key.
    private static readonly string TestSigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    // The first admin seeded at startup (D20): a random password for this test run, nothing in source or configuration.
    internal const string SeedAdminEmail = "seed.admin@examproctoring.test";
    internal static readonly string SeedAdminPassword = "Aa1" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

    // Phase 11 student accounts: generated emails are {AcademicId}@uni.test; the National ID hash key is random per run.
    public const string UniversityDomain = "uni.test";
    private static readonly string TestNationalIdHashKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    // The API's clock for this test host. Tests can freeze it or move it forward for expiry checks.
    public TestClock Clock { get; } = new();

    // The code-execution service stand-in (off unless a test turns it on).
    public FakeCodeRunner CodeRunner { get; } = new();

    // The AI team's face service stand-in (off unless a test turns it on).
    public FakeFaceService Faces { get; } = new();

    // The Examora AI service stand-in (off unless a test turns it on). Tests run AiProctoringJobs themselves: the worker
    // does nothing here, because AiProctoring:Enabled stays false.
    public FakeAiProctoringClient AiProctoring { get; } = new();

    // The webhook secret of this test run: nothing in source or configuration.
    internal static readonly string AiWebhookSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    // The practice question generator stand-in (off unless a test turns it on).
    public FakePracticeGenerator Practice { get; } = new();

    // Emails the API queued (password reset links), instead of sending them.
    public CapturingEmailQueue Emails { get; } = new();

    // The mail server stand-in used when EmailOutboxTests run the outbox processor.
    public FakeEmailSender EmailSender { get; } = new();

    // Identity document files and data protection keys of this test run, in a temporary folder.
    internal static readonly string PrivateStorageRoot = Path.Combine(Path.GetTempPath(), "examora-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Default", TestConnectionString);
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        builder.UseSetting("Seed:AdminEmail", SeedAdminEmail);
        builder.UseSetting("Seed:AdminPassword", SeedAdminPassword);
        builder.UseSetting("IdentityDocuments:RootPath", Path.Combine(PrivateStorageRoot, "documents"));
        builder.UseSetting("IdentityDocuments:KeysPath", Path.Combine(PrivateStorageRoot, "keys"));
        // The website origin for exam-taking (StudentExamTests send it as the browser would).
        builder.UseSetting("Cors:WebExamOrigins:0", WebOrigin);
        builder.UseSetting("StudentAccounts:UniversityDomain", UniversityDomain);
        builder.UseSetting("StudentAccounts:NationalIdHashKey", TestNationalIdHashKey);
        builder.UseSetting("AiProctoring:Instances:0:Url", FakeAiProctoringClient.First);
        builder.UseSetting("AiProctoring:Instances:0:WsUrl", "ws://ai-1.test");
        builder.UseSetting("AiProctoring:Instances:1:Url", FakeAiProctoringClient.Second);
        builder.UseSetting("AiProctoring:Instances:1:WsUrl", "ws://ai-2.test");
        builder.UseSetting("AiProctoring:WebhookSecret", AiWebhookSecret);
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>());

        // Test-only endpoints (TestSupport/AuthorizationProbeController) that exercise the authorization policies.
        // They exist only in this test host, never in the API itself.
        builder.ConfigureTestServices(services =>
        {
            services.AddControllers().AddApplicationPart(typeof(ApiFactory).Assembly);

            // The real time unless a test freezes or advances it (TestSupport/TestClock).
            services.AddSingleton<IClock>(Clock);
            // Emails go to the real outbox table and are captured; the outbox worker is removed below, so nothing is sent.
            services.AddScoped<IEmailQueue>(sp => new CapturingOutboxEmailQueue(Emails,
                ActivatorUtilities.CreateInstance<ExamProctoring.Infrastructure.Email.OutboxEmailQueue>(sp)));
            services.AddScoped<IEmailSender>(_ => EmailSender);
            services.AddScoped<ExamProctoring.Application.CodeExecution.ICodeRunner>(_ =>
                CodeRunner.Enabled ? CodeRunner : new ExamProctoring.Infrastructure.CodeExecution.DisabledCodeRunner());
            services.AddScoped<ExamProctoring.Application.Identity.IFaceVerificationService>(_ =>
                Faces.Enabled ? Faces : new ExamProctoring.Infrastructure.Ai.DisabledFaceVerificationService());
            services.AddSingleton<ExamProctoring.Application.AiProctoring.IAiProctoringClient>(AiProctoring);
            services.AddScoped<ExamProctoring.Application.Practice.IPracticeQuestionGenerator>(_ =>
                Practice.Enabled ? Practice : new ExamProctoring.Infrastructure.Ai.DisabledPracticeGenerator());
            // Tests run generation passes themselves (PracticeGenerationService), so no background pass races with them.
            services.Remove(services.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                && d.ImplementationType == typeof(ExamProctoring.Infrastructure.Practice.PracticeGenerationWorker)));
            // Likewise for the email outbox (EmailOutboxTests run EmailOutboxProcessor themselves).
            services.Remove(services.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                && d.ImplementationType == typeof(ExamProctoring.Infrastructure.Email.EmailOutboxWorker)));
        });
    }

    public async ValueTask InitializeAsync()
    {
        // The database is recreated and migrated before the API starts, as in a real deployment:
        // the API seeds roles at startup and never applies migrations itself.
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(TestConnectionString, sql => sql.UseCompatibilityLevel(DependencyInjection.SqlServerCompatibilityLevel))
            .Options;
        await using (var db = new AppDbContext(options))
        {
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
        }

        // Starts the in-memory API host (and with it the startup seeding).
        _ = Services;
    }
    // Disposal comes from WebApplicationFactory, which already implements IAsyncDisposable.

    private sealed class TestClientIpStartupFilter : IStartupFilter
    {
        private static int _nextAddress = 0x0A000001; // 10.0.0.1

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress =
                    context.Request.Headers.TryGetValue(ClientIpHeader, out var value) && IPAddress.TryParse(value, out var address)
                        ? address
                        : new IPAddress(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(Interlocked.Increment(ref _nextAddress))));
                return nextMiddleware();
            });
            next(app);
        };
    }
}
