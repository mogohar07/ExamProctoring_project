using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.Middleware;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application;
using ExamProctoring.Application.Common;
using ExamProctoring.Infrastructure;
using ExamProctoring.Infrastructure.Persistence;
using System.Net;
using ExamProctoring.Api.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

const string WebExamCorsPolicy = "WebExamApp";

var builder = WebApplication.CreateBuilder(args);

// Outside Development the API refuses to start with unsafe or incomplete hosting settings (CORS origins, AllowedHosts,
// reset link address). See Hosting/HostingChecks.cs and docs/STAGING_DEPLOYMENT_MONSTERASP.md.
if (!builder.Environment.IsDevelopment() && HostingChecks.Problems(builder.Configuration) is { Count: > 0 } hostingProblems)
    throw new InvalidOperationException("The API cannot start with these settings:" + Environment.NewLine
        + string.Join(Environment.NewLine, hostingProblems.Select(p => " - " + p)));

// Behind a reverse proxy or load balancer (not needed for IIS in-process hosting, which sees the client directly):
// ForwardedHeaders:Enabled=true reads X-Forwarded-For / X-Forwarded-Proto, so per-IP rate limits see the real client and
// HTTPS redirection does not loop. Only the proxies listed in ForwardedHeaders:KnownProxies (IP addresses) are trusted;
// with none listed, only a proxy on the same machine is.
var forwarded = builder.Configuration.GetSection("ForwardedHeaders");
var forwardedHeadersEnabled = forwarded.GetValue<bool>("Enabled");
if (forwardedHeadersEnabled)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = forwarded.GetValue<int?>("ForwardLimit") ?? 1;
        foreach (var proxy in forwarded.GetSection("KnownProxies").Get<string[]>() ?? [])
        {
            if (!IPAddress.TryParse(proxy, out var address))
                throw new InvalidOperationException($"ForwardedHeaders:KnownProxies has an invalid IP address: '{proxy}'.");
            options.KnownProxies.Add(address);
        }
    });
}

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = ErrorResults.InvalidModelState);

// Errors: every failure becomes an RFC 9457 ProblemDetails response.
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// OpenAPI document at /openapi/v1.json and Swagger UI at /swagger: always in Development; elsewhere only with
// Swagger:Enabled=true (staging, so the React and Flutter developers can read and try the API); never in Production.
var swaggerRequested = builder.Configuration.GetValue<bool>("Swagger:Enabled");
if (swaggerRequested && builder.Environment.IsProduction())
    throw new InvalidOperationException("Swagger:Enabled is not allowed in the Production environment. Remove the setting.");
var swaggerEnabled = builder.Environment.IsDevelopment() || swaggerRequested;
builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecuritySchemeTransformer>());

// CORS: only the configured web exam app origins (§6.7). Empty list = no cross-origin browser access.
var webExamOrigins = builder.Configuration.GetSection("Cors:WebExamOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddPolicy(WebExamCorsPolicy, policy =>
    policy.WithOrigins(webExamOrigins).AllowAnyHeader().AllowAnyMethod()));

// Per-IP limits on the anonymous auth endpoints (§6.7).
builder.Services.AddApiRateLimiting();

// JWT bearer authentication with the per-request account gate; fallback, default and role policies (§6.1, §6.7).
builder.Services.AddApiAuthentication();
builder.Services.AddApiAuthorization();

builder.Services.AddApplication();
builder.Services.AddInfrastructure();

// Exam settings (D26): validated before the API starts (below) and again on start.
// Proctoring weights, heartbeat and risk thresholds (architecture §5.4).
builder.Services.AddOptions<ExamProctoring.Application.Proctoring.ProctoringOptions>().BindConfiguration(ExamProctoring.Application.Proctoring.ProctoringOptions.SectionName)
    .Validate(options => options.HeartbeatIntervalSeconds is >= 5 and <= 300 && options.HeartbeatGraceSeconds > options.HeartbeatIntervalSeconds
            && options.MediumRiskFrom > 0 && options.HighRiskFrom > options.MediumRiskFrom && options.MaxEventsPerAttempt is >= 10 and <= 100000
            && options.Weights.Values.All(w => w is >= 0 and <= 100),
        "Proctoring settings are out of range (HeartbeatGraceSeconds must exceed HeartbeatIntervalSeconds, HighRiskFrom must exceed MediumRiskFrom, weights 0-100).")
    .ValidateOnStart();

// Exam monitoring frames with the AI service (docs/AI_SERVICE_CONTRACT.md §4b).
builder.Services.AddOptions<ExamProctoring.Application.Proctoring.ProctoringFrameOptions>().BindConfiguration(ExamProctoring.Application.Proctoring.ProctoringFrameOptions.SectionName)
    .Validate(o => o.FrameIntervalSeconds is >= 2 and <= 120 && o.MinIntervalSeconds >= 0 && o.MinIntervalSeconds <= o.FrameIntervalSeconds
            && o.NoFaceFrames is >= 1 and <= 50 && o.MultipleFacesFrames is >= 1 and <= 50 && o.LookingAwayFrames is >= 1 and <= 50
            && o.PhoneWindow is >= 1 and <= 50 && o.PhoneHits >= 1 && o.PhoneHits <= o.PhoneWindow
            && o.CalibrationFrames is >= 1 and <= 50 && o.CalibrationMaxYaw is > 0 and <= 2 && o.EventCooldownSeconds is >= 0 and <= 3600
            && o.IdentityCheckMinutes is >= 1 and <= 120 && o.IdentityMismatchConfirmations is >= 1 and <= 10,
        "ProctoringFrames settings are out of range.")
    .ValidateOnStart();

// Anti-collusion report thresholds (FR-31).
builder.Services.AddOptions<ExamProctoring.Application.Proctoring.CollusionOptions>().BindConfiguration(ExamProctoring.Application.Proctoring.CollusionOptions.SectionName)
    .Validate(options => options.IsValid(), "Collusion settings are out of range (ThresholdPercent 50-100, MinWords 1-500, ShingleSize 1-10).")
    .ValidateOnStart();

builder.Services.AddOptions<ExamOptions>().BindConfiguration(ExamOptions.SectionName)
    .Validate(options => options.WarningLimit is >= ExamOptions.MinWarningLimit and <= ExamOptions.MaxWarningLimit,
        $"Exams:WarningLimit must be between {ExamOptions.MinWarningLimit} and {ExamOptions.MaxWarningLimit}.")
    .Validate(options => options.MaxMcqOptions >= ExamOptions.MinMaxMcqOptions,
        $"Exams:MaxMcqOptions must be at least {ExamOptions.MinMaxMcqOptions}.")
    .Validate(options => options.DefaultCodeTimeLimitSeconds is >= ExamOptions.MinCodeTimeLimitSeconds and <= ExamOptions.MaxCodeTimeLimitSeconds,
        $"Exams:DefaultCodeTimeLimitSeconds must be between {ExamOptions.MinCodeTimeLimitSeconds} and {ExamOptions.MaxCodeTimeLimitSeconds}.")
    .ValidateOnStart();

var app = builder.Build();

// Fail fast, before touching the database, if the Jwt settings are missing or invalid (§6.8, D12).
// The error lists what is wrong without ever including the signing key.
_ = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value;
_ = app.Services.GetRequiredService<IOptions<AuthOptions>>().Value;
_ = app.Services.GetRequiredService<IOptions<ExamOptions>>().Value;

// Roles and the first admin (§6.8, D20). Fails startup if no admin exists and the Seed settings are missing or invalid.
// Needs the migrations applied first; they are never applied here.
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<DataSeeder>().SeedAsync();
}

if (forwardedHeadersEnabled)
    app.UseForwardedHeaders();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (!app.Environment.IsDevelopment())
    app.UseHsts();

if (swaggerEnabled)
{
    // Anonymous, or the fallback policy would require a token for the document.
    app.MapOpenApi().AllowAnonymous();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "ExamProctoring API v1"));
}

app.UseHttpsRedirection();
app.UseCors(WebExamCorsPolicy);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();

app.Run();
