using ExamProctoring.Api.Errors;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ExamProctoring.Api.Authorization;

// Exam-taking is allowed on the React website only. Two checks, both required:
//  1. The session was opened on the website: the access token carries cli=web, which login sets only when the login
//     request came from an origin in Cors:WebExamOrigins (and refresh keeps for the session).
//  2. This request comes from a browser on the website: its Origin is in Cors:WebExamOrigins, or (same-site requests
//     without an Origin header, such as a GET behind a reverse proxy) the browser's Sec-Fetch-Site is same-origin.
// A non-browser client can forge these headers; this keeps the mobile app and ordinary tools out, and proctoring adds
// the rest. See docs/PROCTORING_SETUP.md.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireWebExamClientAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var currentUser = http.RequestServices.GetRequiredService<ICurrentUser>();
        var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
        var origin = http.Request.Headers.Origin.ToString();
        var fetchSite = http.Request.Headers["Sec-Fetch-Site"].ToString();

        var fromWebsite = string.IsNullOrEmpty(origin)
            ? string.Equals(fetchSite, "same-origin", StringComparison.OrdinalIgnoreCase)
            : HttpClientContext.IsAllowed(origin, configuration);

        if (currentUser.ClientKind != ClientKinds.Web || !fromWebsite)
        {
            if (context.Controller is ControllerBase controller)
            {
                context.Result = controller.ToProblem(new AppError(ErrorCodes.WebClientRequired,
                    "Exams can only be taken on the Examora website. Sign in on the website and open the exam there."));
                return;
            }

            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }

        await next();
    }
}
