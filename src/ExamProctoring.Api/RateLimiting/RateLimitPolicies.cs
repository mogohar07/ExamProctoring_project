using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.RateLimiting;

// Per-IP fixed-window limits (§6.7): the anonymous auth endpoints (register 5/min, login 10/min, refresh 30/min) and
// the Word import (10/min) and password recovery (5/min). Rate limiting runs before authentication, so the client IP is the only key available.
public static class RateLimitPolicies
{
    public const string Register = "register";
    public const string Login = "login";
    public const string Refresh = "refresh";
    public const string DocxImport = "docx-import";
    public const string PasswordReset = "password-reset";
    public const string CodeRun = "code-run";
    public const string AiGenerate = "ai-generate";
    public const string FaceCheck = "face-check";
    public const string LectureUpload = "lecture-upload";
    public const string ProctoringFrame = "proctoring-frame";

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            // An empty 429 response; UseStatusCodePages turns it into ProblemDetails.
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(Register, context => PerIpPerMinute(context, permitLimit: 5));
            options.AddPolicy(Login, context => PerIpPerMinute(context, permitLimit: 10));
            options.AddPolicy(Refresh, context => PerIpPerMinute(context, permitLimit: 30));
            options.AddPolicy(DocxImport, context => PerIpPerMinute(context, permitLimit: 10));
            options.AddPolicy(PasswordReset, context => PerIpPerMinute(context, permitLimit: 5));
            // Each run uses the code-execution service once per test.
            options.AddPolicy(CodeRun, context => PerIpPerMinute(context, permitLimit: 20));
            // Each generation is a paid AI provider call.
            options.AddPolicy(AiGenerate, context => PerIpPerMinute(context, permitLimit: 10));
            // Face registration and the pre-exam identity check each call the AI service (also limited per student and exam).
            options.AddPolicy(FaceCheck, context => PerIpPerMinute(context, permitLimit: 10));
            // Exam monitoring: one frame every few seconds per student, and a whole class can share one IP address
            // (also limited per attempt by ProctoringFrames:MinIntervalSeconds).
            options.AddPolicy(ProctoringFrame, context => PerIpPerMinute(context, permitLimit: 1200));
            // Lecture files are read in memory (up to 10 MB each).
            options.AddPolicy(LectureUpload, context => PerIpPerMinute(context, permitLimit: 10));
        });

        return services;
    }

    private static RateLimitPartition<string> PerIpPerMinute(HttpContext context, int permitLimit) =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
}
