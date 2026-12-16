using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Users;
using ExamProctoring.Application.Ai;
using ExamProctoring.Application.CodeExecution;
using ExamProctoring.Infrastructure.Ai;
using ExamProctoring.Infrastructure.CodeExecution;
using ExamProctoring.Infrastructure.Documents;
using ExamProctoring.Infrastructure.Email;
using ExamProctoring.Infrastructure.Security;
using ExamProctoring.Infrastructure.Identity;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Default";

    // SQL Server 2022. Keeps JSON columns as nvarchar(max); level 170 would need SQL Server 2025 (§4.6).
    public const int SqlServerCompatibilityLevel = 160;

    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        // The connection string is read when the DbContext is first created, not at registration,
        // so configuration added later (User Secrets, environment variables, test overrides) is honoured.
        services.AddDbContext<AppDbContext>((serviceProvider, options) =>
        {
            var connectionString = serviceProvider.GetRequiredService<IConfiguration>()
                .GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException(
                    $"Connection string '{ConnectionStringName}' is not configured. " +
                    "In development, set it with: dotnet user-secrets set \"ConnectionStrings:Default\" \"...\" --project src/ExamProctoring.Api");

            options.UseSqlServer(connectionString, sql => sql.UseCompatibilityLevel(SqlServerCompatibilityLevel));
        });
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        // AddIdentityCore, not AddIdentity: no cookie schemes; the API uses JWT bearer tokens (§4.6).
        services.AddIdentityCore<ApplicationUser>(IdentityConfiguration.Configure)
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager();

        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<DataSeeder>();
        services.AddOptions<AdminSeedOptions>().BindConfiguration(AdminSeedOptions.SectionName);

        // Account settings (§6.8, D18): validated before the API starts (Program.cs) and again on start.
        services.AddOptions<AuthOptions>().BindConfiguration(AuthOptions.SectionName)
            .Validate(options => options.TemporaryPasswordHours > 0, "Auth:TemporaryPasswordHours must be greater than 0.")
            .ValidateOnStart();

        // JWT settings (§6.8): bound from "Jwt", validated before the API starts (Program.cs) and again on start.
        services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        services.AddSingleton<ITokenService, JwtTokenService>();

        // Word (.docx) reading for the exam import; stateless and in memory.
        services.AddSingleton<IDocxTextExtractor, OpenXmlDocxTextExtractor>();
        services.AddSingleton<Application.Accounts.Import.IStudentSpreadsheet, OpenXmlStudentSpreadsheet>();

        // Password recovery (forgot/reset password).
        services.AddOptions<PasswordResetOptions>().BindConfiguration(PasswordResetOptions.SectionName)
            .Validate(options => options.TokenMinutes is >= 5 and <= 1440, "PasswordReset:TokenMinutes must be between 5 and 1440.")
            .Validate(options => options.MaxRequestsPerHour is >= 1 and <= 20, "PasswordReset:MaxRequestsPerHour must be between 1 and 20.")
            .Validate(options => IsAllowedFrontendUrl(options.FrontendBaseUrl),
                "PasswordReset:FrontendBaseUrl must be an absolute https URL (http is allowed for localhost only).")
            .ValidateOnStart();

        // Instructor activation links (Phase 10, TL-A).
        services.AddOptions<AccountActivationOptions>().BindConfiguration(AccountActivationOptions.SectionName)
            .Validate(options => options.TokenHours is >= 1 and <= 336, "AccountActivation:TokenHours must be between 1 and 336.")
            .Validate(options => options.MaxEmailsPerHour is >= 1 and <= 20, "AccountActivation:MaxEmailsPerHour must be between 1 and 20.")
            .ValidateOnStart();

        // Student accounts from the per-course import and Admin creation (Phase 11, TL-B). Empty UniversityDomain or
        // NationalIdHashKey is allowed at startup (those endpoints answer 503 student_accounts_not_configured), but a value
        // that is set must be usable.
        services.AddOptions<StudentAccountOptions>().BindConfiguration(StudentAccountOptions.SectionName)
            .Validate(options => string.IsNullOrWhiteSpace(options.UniversityDomain)
                    || Uri.CheckHostName(options.UniversityDomain.Trim()) == UriHostNameType.Dns && options.UniversityDomain.Contains('.'),
                "StudentAccounts:UniversityDomain must be a domain name such as uni.edu.eg.")
            .Validate(options => string.IsNullOrWhiteSpace(options.NationalIdHashKey) || options.HashKeyBytes() is not null,
                "StudentAccounts:NationalIdHashKey must be Base64 of at least 32 bytes.")
            .Validate(options => IsValidPattern(options.AcademicIdPattern), "StudentAccounts:AcademicIdPattern must be a valid regular expression.")
            .ValidateOnStart();

        // Email: written to the database outbox with the change that caused it, and delivered in the background (with
        // retries) so requests never wait for the mail server and no email is lost on a restart.
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.SectionName)
            .Validate(options => options.Mode != EmailDeliveryMode.Smtp || !string.IsNullOrWhiteSpace(options.Smtp.Host),
                "Email:Smtp:Host is required when Email:Mode is Smtp.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.FromAddress), "Email:FromAddress is required.")
            .Validate(options => options.Outbox.IsValid(), "Email:Outbox settings are out of range.")
            .ValidateOnStart();
        // D5: Pickup only in Development; Staging, Production and other environments accept Smtp or Disabled.
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
        services.AddSingleton<EmailBodyProtector>();
        services.AddScoped<IEmailQueue, OutboxEmailQueue>();
        services.AddScoped<IEmailSender, ConfiguredEmailSender>();
        services.AddScoped<EmailOutboxProcessor>();
        services.AddHostedService<EmailOutboxWorker>();

        // Closes attempts whose time is over (students who never pressed Submit).
        services.AddHostedService<Attempts.AttemptAutoSubmitService>();

        // Code execution: a separate sandbox service (Judge0), or Disabled. Student code never runs in this process.
        services.AddOptions<CodeExecutionOptions>().BindConfiguration(CodeExecutionOptions.SectionName)
            .Validate(options => options.Provider != CodeExecutionProvider.Judge0
                    || (Uri.TryCreate(options.Judge0.BaseUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)),
                "CodeExecution:Judge0:BaseUrl must be an absolute http(s) URL when CodeExecution:Provider is Judge0.")
            .Validate(options => options.MemoryLimitKb is >= 16384 and <= 2097152 && options.MaxOutputKb is >= 1 and <= 4096
                    && options.GradingBatchSize is >= 1 and <= 500 && options.Judge0.RequestTimeoutSeconds is >= 5 and <= 600,
                "CodeExecution limits are out of range.")
            .ValidateOnStart();
        services.AddHttpClient<Judge0CodeRunner>((sp, http) =>
        {
            var judge0 = sp.GetRequiredService<IOptions<CodeExecutionOptions>>().Value.Judge0;
            if (Uri.TryCreate(judge0.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri))
                http.BaseAddress = baseUri;
            http.Timeout = TimeSpan.FromSeconds(judge0.RequestTimeoutSeconds);
            if (!string.IsNullOrEmpty(judge0.AuthToken))
                http.DefaultRequestHeaders.Add(judge0.AuthHeader, judge0.AuthToken);
        });
        services.AddScoped<ICodeRunner>(sp =>
            sp.GetRequiredService<IOptions<CodeExecutionOptions>>().Value.Provider == CodeExecutionProvider.Judge0
                ? sp.GetRequiredService<Judge0CodeRunner>()
                : new DisabledCodeRunner());
        services.AddHostedService<CodeGradingWorker>();

        // AI starter code: Disabled unless a provider and its key are configured.
        services.AddOptions<AiOptions>().BindConfiguration(AiOptions.SectionName)
            .Validate(options => options.Provider != AiProvider.Anthropic || !string.IsNullOrWhiteSpace(options.Anthropic.ApiKey),
                "Ai:Anthropic:ApiKey is required when Ai:Provider is Anthropic (user secrets or the Ai__Anthropic__ApiKey environment variable).")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Anthropic.Model) && options.Anthropic.MaxTokens is >= 256 and <= 64000
                    && options.Anthropic.TimeoutSeconds is >= 10 and <= 600,
                "Ai:Anthropic settings are out of range.")
            .ValidateOnStart();
        services.AddSingleton<IStarterCodeGenerator>(sp =>
            sp.GetRequiredService<IOptions<AiOptions>>().Value.Provider == AiProvider.Anthropic
                ? new AnthropicStarterCodeGenerator(sp.GetRequiredService<IOptions<AiOptions>>())
                : new DisabledStarterCodeGenerator());

        // The AI team's service (docs/AI_SERVICE_CONTRACT.md) and the features that use it. Face verification is Disabled
        // unless FaceVerification:Provider is AiService; the provider is never switched automatically.
        services.AddOptions<AiServiceOptions>().BindConfiguration(AiServiceOptions.SectionName)
            .Validate(options => options.FaceTimeoutSeconds is >= 2 and <= 60 && options.GenerationTimeoutSeconds is >= 10 and <= 600,
                "AiService timeouts are out of range.")
            .ValidateOnStart();
        services.AddOptions<Application.Identity.FaceVerificationOptions>().BindConfiguration(Application.Identity.FaceVerificationOptions.SectionName)
            .Validate(options => options.VerificationValidMinutes is >= 1 and <= 60 && options.MaxChecksPerHour is >= 1 and <= 100,
                "FaceVerification:VerificationValidMinutes must be 1-60 and MaxChecksPerHour 1-100.")
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<Application.Identity.FaceVerificationOptions>, FaceVerificationProviderValidator>();
        services.AddHttpClient<AiServiceFaceVerification>((sp, http) =>
        {
            var ai = sp.GetRequiredService<IOptions<AiServiceOptions>>().Value;
            if (ai.HasValidBaseUrl())
                http.BaseAddress = new Uri(ai.BaseUrl.TrimEnd('/') + "/");
            http.Timeout = TimeSpan.FromSeconds(ai.FaceTimeoutSeconds);
            http.MaxResponseContentBufferSize = 1024 * 1024;
        });
        services.AddScoped<Application.Identity.IFaceVerificationService>(sp =>
            sp.GetRequiredService<IOptions<Application.Identity.FaceVerificationOptions>>().Value.Provider == Application.Identity.FaceVerificationProvider.AiService
                ? sp.GetRequiredService<AiServiceFaceVerification>()
                : new DisabledFaceVerificationService());
        // Exam monitoring frames (contract §4b) use the same AI service, address and key as face verification.
        services.AddHttpClient<AiServiceProctoringAnalyzer>((sp, http) =>
        {
            var ai = sp.GetRequiredService<IOptions<AiServiceOptions>>().Value;
            if (ai.HasValidBaseUrl())
                http.BaseAddress = new Uri(ai.BaseUrl.TrimEnd('/') + "/");
            http.Timeout = TimeSpan.FromSeconds(ai.FaceTimeoutSeconds);
            http.MaxResponseContentBufferSize = 64 * 1024;
        });
        services.AddScoped<Application.Proctoring.IProctoringFrameAnalyzer>(sp =>
            sp.GetRequiredService<IOptions<Application.Identity.FaceVerificationOptions>>().Value.Provider == Application.Identity.FaceVerificationProvider.AiService
                ? sp.GetRequiredService<AiServiceProctoringAnalyzer>()
                : new DisabledProctoringAnalyzer());

        // Sprint 3 AI self-assessment: lecture text extraction (PDF, Word) and practice question generation. Disabled
        // unless PracticeGeneration:Provider is AiService or Anthropic; never switched automatically (Anthropic costs money).
        services.AddSingleton<Application.Practice.ILectureTextExtractor, Practice.LectureTextExtractor>();
        services.AddOptions<Application.Practice.PracticeOptions>().BindConfiguration(Application.Practice.PracticeOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<Application.Practice.PracticeOptions>, PracticeGenerationProviderValidator>();
        services.AddHttpClient<AiServicePracticeGenerator>((sp, http) =>
        {
            var ai = sp.GetRequiredService<IOptions<AiServiceOptions>>().Value;
            if (ai.HasValidBaseUrl())
                http.BaseAddress = new Uri(ai.BaseUrl.TrimEnd('/') + "/");
            http.Timeout = TimeSpan.FromSeconds(ai.GenerationTimeoutSeconds);
            http.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        });
        services.AddSingleton<AnthropicPracticeGenerator>();
        services.AddScoped<Application.Practice.IPracticeQuestionGenerator>(sp =>
            sp.GetRequiredService<IOptions<Application.Practice.PracticeOptions>>().Value.Provider switch
            {
                Application.Practice.PracticeProvider.AiService => sp.GetRequiredService<AiServicePracticeGenerator>(),
                Application.Practice.PracticeProvider.Anthropic => sp.GetRequiredService<AnthropicPracticeGenerator>(),
                _ => new DisabledPracticeGenerator(),
            });
        services.AddHostedService<Practice.PracticeGenerationWorker>();

        // Identity documents: encrypted with Data Protection, stored as files outside the web root.
        services.AddOptions<IdentityDocumentOptions>().BindConfiguration(IdentityDocumentOptions.SectionName)
            .Validate(options => !string.IsNullOrWhiteSpace(options.RootPath) && !string.IsNullOrWhiteSpace(options.KeysPath),
                "IdentityDocuments:RootPath and IdentityDocuments:KeysPath are required.")
            .ValidateOnStart();
        services.AddDataProtection().SetApplicationName("Examora");
        services.AddSingleton<IConfigureOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>>(sp =>
        {
            var documents = sp.GetRequiredService<IOptions<IdentityDocumentOptions>>().Value;
            var environment = sp.GetRequiredService<IHostEnvironment>();
            var keys = new DirectoryInfo(Path.GetFullPath(documents.KeysPath, environment.ContentRootPath));
            return new ConfigureOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(options =>
                options.XmlRepository = new Microsoft.AspNetCore.DataProtection.Repositories.FileSystemXmlRepository(
                    keys, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance));
        });
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<IIdentityDocumentStore, FileSystemIdentityDocumentStore>();

        services.AddHealthChecks()
            .AddDbContextCheck<AppDbContext>("database");

        return services;
    }

    private static bool IsAllowedFrontendUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    private static bool IsValidPattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;
        try
        {
            _ = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
