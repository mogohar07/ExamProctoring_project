using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.Controllers;

// Sprint 2 identity: a student's reference face (any client) and the pre-exam identity check (exam website only).
// Photos are multipart "photo" fields: JPEG or PNG, at most 2 MB. Both call the AI service, so both are rate-limited.
// Admin management of a student's face is in AdminAccountsController.
[ApiController]
[Route("api")]
[Authorize(Policy = AuthorizationPolicies.StudentOnly)]
public sealed class FaceController(FaceRegistrationService registrations, IdentityVerificationService verifications) : ControllerBase
{
    // The photo plus the multipart framing.
    internal const long PhotoFormMaxBytes = FacePhoto.MaxBytes + 64 * 1024;

    [HttpGet("me/face")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<FaceRegistrationResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(CancellationToken ct)
    {
        var result = await registrations.GetMineAsync(ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Registers the caller's face once. 422 face_not_accepted lists the problems (no_face, multiple_faces, ...).
    [HttpPost("me/face")]
    [EnableRateLimiting(RateLimitPolicies.FaceCheck)]
    [DisableFormValueBinding]
    [RequestSizeLimit(PhotoFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = PhotoFormMaxBytes, MemoryBufferThreshold = (int)PhotoFormMaxBytes)]
    [ProducesResponseType<FaceRegistrationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> RegisterMine(CancellationToken ct)
    {
        var (photo, problem) = await FacePhotoForm.ReadAsync(this, ct);
        if (problem is not null)
            return problem;
        var result = await registrations.RegisterMineAsync(photo, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    // First-time identity registration from the student's Academic ID card photo (multipart "photo"): the card is stored
    // and its face becomes the reference for the pre-exam check. 409 face_already_registered when a reference exists.
    [HttpPost("me/identity-card")]
    [EnableRateLimiting(RateLimitPolicies.FaceCheck)]
    [DisableFormValueBinding]
    [RequestSizeLimit(PhotoFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = PhotoFormMaxBytes, MemoryBufferThreshold = (int)PhotoFormMaxBytes)]
    [ProducesResponseType<FaceRegistrationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> RegisterIdentityCard(CancellationToken ct)
    {
        var (photo, problem) = await FacePhotoForm.ReadAsync(this, ct);
        if (problem is not null)
            return problem;
        var result = await registrations.RegisterMyIdentityCardAsync(photo, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    // The Admin already uploaded the card: use it as the reference, with no new upload. 404 identity_card_not_found.
    [HttpPost("me/identity-card/use-existing")]
    [EnableRateLimiting(RateLimitPolicies.FaceCheck)]
    [ProducesResponseType<FaceRegistrationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> UseExistingIdentityCard(CancellationToken ct)
    {
        var result = await registrations.RegisterFromStoredIdentityCardAsync(ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    // The pre-exam check. 200 with verified false (and the problems) is a normal outcome; the student may try again.
    [HttpPost("exams/{id}/identity-verification")]
    [RequireWebExamClient]
    [EnableRateLimiting(RateLimitPolicies.FaceCheck)]
    [DisableFormValueBinding]
    [RequestSizeLimit(PhotoFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = PhotoFormMaxBytes, MemoryBufferThreshold = (int)PhotoFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<IdentityVerificationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Verify(string id, CancellationToken ct)
    {
        var (photo, problem) = await FacePhotoForm.ReadAsync(this, ct);
        if (problem is not null)
            return problem;
        var result = await verifications.VerifyAsync(id, photo, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }
}

// Reads the multipart "photo" field (at most FacePhoto.MaxBytes) for the face endpoints.
internal static class FacePhotoForm
{
    public static async Task<(UploadedFile? Photo, IActionResult? Problem)> ReadAsync(ControllerBase controller, CancellationToken ct)
    {
        var request = controller.Request;
        if (!request.HasFormContentType)
            return (null, controller.ToProblem(Error("The request must be multipart/form-data with a photo field.")));
        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            return (null, controller.ToProblem(Error("The form could not be read.")));
        }

        var file = form.Files.GetFile("photo");
        if (file is null)
            return (null, null);
        if (file.Length > FacePhoto.MaxBytes)
            return (null, controller.PayloadTooLarge("The photo must be at most 2 MB."));

        using var buffer = new MemoryStream((int)file.Length);
        await using (var stream = file.OpenReadStream())
            await stream.CopyToAsync(buffer, ct);
        return (new UploadedFile(file.FileName, buffer.ToArray()), null);
    }

    private static AppError Error(string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { ["photo"] = [message] });
}
