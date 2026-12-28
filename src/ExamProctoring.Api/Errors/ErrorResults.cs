using System.Text.Json;
using ExamProctoring.Application.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ExamProctoring.Api.Errors;

// Turns application errors into ProblemDetails responses with a stable "code" extension (§6.7).
public static class ErrorResults
{
    public const string CodeExtension = "code";

    private static readonly Dictionary<string, int> StatusCodesByErrorCode = new()
    {
        [ErrorCodes.ValidationFailed] = StatusCodes.Status400BadRequest,
        [ErrorCodes.DuplicateAccount] = StatusCodes.Status409Conflict,
        [ErrorCodes.TokenInvalid] = StatusCodes.Status401Unauthorized,
        [ErrorCodes.InvalidCredentials] = StatusCodes.Status401Unauthorized,
        [ErrorCodes.AccountLocked] = StatusCodes.Status401Unauthorized,
        [ErrorCodes.AccountDeactivated] = StatusCodes.Status403Forbidden,
        [ErrorCodes.TemporaryPasswordExpired] = StatusCodes.Status403Forbidden,
        [ErrorCodes.RefreshTokenReused] = StatusCodes.Status401Unauthorized,
        [ErrorCodes.AccountNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.AccountStatusUnchanged] = StatusCodes.Status409Conflict,
        [ErrorCodes.AccountNotActive] = StatusCodes.Status409Conflict,
        [ErrorCodes.PasswordResetLimit] = StatusCodes.Status429TooManyRequests,
        [ErrorCodes.ExamNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.ExamNotEditable] = StatusCodes.Status409Conflict,
        [ErrorCodes.QuestionNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.ExamNotPublishable] = StatusCodes.Status409Conflict,
        [ErrorCodes.ExamAudienceRequired] = StatusCodes.Status409Conflict,
        [ErrorCodes.ExamCourseRequired] = StatusCodes.Status409Conflict,
        [ErrorCodes.ExamAudienceByCourse] = StatusCodes.Status409Conflict,
        [ErrorCodes.StudentImportHasErrors] = StatusCodes.Status422UnprocessableEntity,
        [ErrorCodes.ExamNotUnpublishable] = StatusCodes.Status409Conflict,
        [ErrorCodes.ExamNotCancellable] = StatusCodes.Status409Conflict,
        [ErrorCodes.ImportFileUnsupported] = StatusCodes.Status400BadRequest,
        [ErrorCodes.ImportFileUnreadable] = StatusCodes.Status400BadRequest,
        [ErrorCodes.ResetTokenInvalid] = StatusCodes.Status400BadRequest,
        [ErrorCodes.ResetTokenExpired] = StatusCodes.Status400BadRequest,
        [ErrorCodes.AccountPendingActivation] = StatusCodes.Status403Forbidden,
        [ErrorCodes.ActivationTokenInvalid] = StatusCodes.Status400BadRequest,
        [ErrorCodes.ActivationTokenExpired] = StatusCodes.Status400BadRequest,
        [ErrorCodes.AccountNotPending] = StatusCodes.Status409Conflict,
        [ErrorCodes.ActivationEmailLimit] = StatusCodes.Status429TooManyRequests,
        [ErrorCodes.StudentAccountsNotConfigured] = StatusCodes.Status503ServiceUnavailable,
        [ErrorCodes.StudentImportConflict] = StatusCodes.Status409Conflict,
        [ErrorCodes.StudentImportNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.EmailConfirmationTokenInvalid] = StatusCodes.Status400BadRequest,
        [ErrorCodes.EmailConfirmationTokenExpired] = StatusCodes.Status400BadRequest,
        [ErrorCodes.EmailAlreadyConfirmed] = StatusCodes.Status409Conflict,
        [ErrorCodes.EmailConfirmationLimit] = StatusCodes.Status429TooManyRequests,
        [ErrorCodes.ResponsibleInstructorUnchanged] = StatusCodes.Status409Conflict,
        [ErrorCodes.ResponsibleInstructorRequired] = StatusCodes.Status409Conflict,
        [ErrorCodes.DocumentNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.SubjectNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.SubjectInUse] = StatusCodes.Status409Conflict,
        [ErrorCodes.GroupNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.DuplicateSubject] = StatusCodes.Status409Conflict,
        [ErrorCodes.SubjectArchived] = StatusCodes.Status409Conflict,
        [ErrorCodes.SubjectStatusUnchanged] = StatusCodes.Status409Conflict,
        [ErrorCodes.WebClientRequired] = StatusCodes.Status403Forbidden,
        [ErrorCodes.ExamNotAvailable] = StatusCodes.Status409Conflict,
        [ErrorCodes.AttemptNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.AttemptClosed] = StatusCodes.Status409Conflict,
        [ErrorCodes.BackNavigationDisabled] = StatusCodes.Status409Conflict,
        [ErrorCodes.AttemptNotSubmitted] = StatusCodes.Status409Conflict,
        [ErrorCodes.ResultsNotReady] = StatusCodes.Status409Conflict,
        [ErrorCodes.ExamNotEnded] = StatusCodes.Status409Conflict,
        [ErrorCodes.StudentsManagedByAdmin] = StatusCodes.Status403Forbidden,
        [ErrorCodes.IdentityCardNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.ResultNotAvailable] = StatusCodes.Status404NotFound,
        [ErrorCodes.CodeExecutionUnavailable] = StatusCodes.Status503ServiceUnavailable,
        [ErrorCodes.AiNotConfigured] = StatusCodes.Status503ServiceUnavailable,
        [ErrorCodes.AiFailed] = StatusCodes.Status502BadGateway,
        [ErrorCodes.ConsentRequired] = StatusCodes.Status409Conflict,
        [ErrorCodes.IncidentNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.NotificationNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.AiServiceUnavailable] = StatusCodes.Status503ServiceUnavailable,
        [ErrorCodes.PreExamRequired] = StatusCodes.Status409Conflict,
        [ErrorCodes.PreExamBlocked] = StatusCodes.Status409Conflict,
        [ErrorCodes.AiServerFull] = StatusCodes.Status503ServiceUnavailable,
        [ErrorCodes.FaceReferenceUnusable] = StatusCodes.Status422UnprocessableEntity,
        [ErrorCodes.AiSessionNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.EvidenceNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.FaceNotAccepted] = StatusCodes.Status422UnprocessableEntity,
        [ErrorCodes.FaceAlreadyRegistered] = StatusCodes.Status409Conflict,
        [ErrorCodes.FaceNotRegistered] = StatusCodes.Status409Conflict,
        [ErrorCodes.FaceNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.IdentityVerificationRequired] = StatusCodes.Status409Conflict,
        [ErrorCodes.IdentityVerificationNotRequired] = StatusCodes.Status409Conflict,
        [ErrorCodes.IdentityVerificationLimit] = StatusCodes.Status429TooManyRequests,
        [ErrorCodes.LectureNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.DuplicateLecture] = StatusCodes.Status409Conflict,
        [ErrorCodes.LectureLimitReached] = StatusCodes.Status409Conflict,
        [ErrorCodes.LectureTextInsufficient] = StatusCodes.Status422UnprocessableEntity,
        [ErrorCodes.PracticeExamNotFound] = StatusCodes.Status404NotFound,
        [ErrorCodes.PracticeExamNotReady] = StatusCodes.Status409Conflict,
        [ErrorCodes.PracticeDailyLimit] = StatusCodes.Status429TooManyRequests,
    };

    // statusCode overrides the usual status for the code, for an endpoint that documents a different one.
    public static IActionResult ToProblem(this ControllerBase controller, AppError error, int? statusCode = null)
    {
        statusCode ??= StatusCodesByErrorCode.GetValueOrDefault(error.Code, StatusCodes.Status500InternalServerError);
        var factory = controller.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();

        ProblemDetails problem;
        if (error.FieldErrors is not null)
        {
            // Field names in the same camelCase as the JSON request (fullName, email, ...).
            var modelState = new ModelStateDictionary();
            foreach (var (field, messages) in error.FieldErrors)
            {
                foreach (var message in messages)
                    modelState.AddModelError(JsonNamingPolicy.CamelCase.ConvertName(field), message);
            }

            problem = factory.CreateValidationProblemDetails(controller.HttpContext, modelState, statusCode, detail: error.Message);
        }
        else
        {
            problem = factory.CreateProblemDetails(controller.HttpContext, statusCode, detail: error.Message);
        }

        problem.Extensions[CodeExtension] = error.Code;
        return ProblemResult(problem);
    }

    // [ApiController] model-binding failures (malformed JSON, missing body) use the same code as validator failures.
    public static IActionResult InvalidModelState(ActionContext context)
    {
        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var problem = factory.CreateValidationProblemDetails(context.HttpContext, context.ModelState, StatusCodes.Status400BadRequest);
        problem.Extensions[CodeExtension] = ErrorCodes.ValidationFailed;
        return ProblemResult(problem);
    }

    // 413 with the same title as the size-limit responses of GlobalExceptionHandler, for a limit the endpoint checks
    // itself (the in-memory test server does not enforce request body limits).
    public static IActionResult PayloadTooLarge(this ControllerBase controller, string detail)
    {
        var factory = controller.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var problem = factory.CreateProblemDetails(controller.HttpContext, StatusCodes.Status413PayloadTooLarge,
            title: "The request body is too large.", detail: detail);
        return ProblemResult(problem);
    }

    private static ObjectResult ProblemResult(ProblemDetails problem) => new(problem)
    {
        StatusCode = problem.Status,
        ContentTypes = { "application/problem+json" },
    };
}
