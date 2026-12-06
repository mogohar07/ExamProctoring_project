using System.Globalization;
using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Application.Practice;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.Controllers;

// Phase 13 (TL-D, Q16): AI question generation for an exam the instructor manages. The answer is a preview only:
// nothing is stored until the instructor adds each reviewed question with POST /api/exams/{id}/questions.
[ApiController]
[Route("api")]
[Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
public sealed class QuestionGenerationController(QuestionGenerationService generation) : ControllerBase
{
    // The file plus the other fields (pasted text up to about 120,000 characters) and the multipart framing.
    private const long FormMaxBytes = PracticeOptions.MaxLectureBytes + 512 * 1024;

    // multipart/form-data: file (PDF or .docx) or text, questionCount, difficulty, language, optionsPerQuestion,
    // allowMultipleAnswers. Waits for the AI provider (usually under a minute).
    [HttpPost("exams/{id}/questions/generate")]
    [EnableRateLimiting(RateLimitPolicies.AiGenerate)]
    [DisableFormValueBinding]
    [RequestSizeLimit(FormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = FormMaxBytes, MemoryBufferThreshold = 1024 * 1024, ValueLengthLimit = 512 * 1024)]
    [ProducesResponseType<GeneratedQuestionsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Generate(string id, CancellationToken ct)
    {
        if (!Request.HasFormContentType)
            return this.ToProblem(Invalid("file", "The request must be multipart/form-data with a file or text field."));
        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            return this.ToProblem(Invalid("file", "The form could not be read."));
        }

        UploadedFile? uploaded = null;
        if (form.Files.GetFile("file") is { } file)
        {
            if (file.Length > PracticeOptions.MaxLectureBytes)
                return this.PayloadTooLarge($"The file must be at most {PracticeOptions.MaxLectureBytes / (1024 * 1024)} MB.");
            using var buffer = new MemoryStream((int)file.Length);
            await using (var stream = file.OpenReadStream())
                await stream.CopyToAsync(buffer, ct);
            uploaded = new UploadedFile(file.FileName, buffer.ToArray());
        }

        var errors = new Dictionary<string, string[]>();
        var request = new GenerateQuestionsRequest(
            uploaded,
            Text(form, "text"),
            Int(form, "questionCount", errors),
            Text(form, "difficulty"),
            Text(form, "language"),
            Int(form, "optionsPerQuestion", errors),
            Bool(form, "allowMultipleAnswers", errors));
        if (errors.Count > 0)
            return this.ToProblem(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var result = await generation.GenerateAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    private static string? Text(IFormCollection form, string name) =>
        form.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value.ToString()) ? value.ToString() : null;

    private static int? Int(IFormCollection form, string name, Dictionary<string, string[]> errors)
    {
        if (Text(form, name) is not { } value)
            return null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            return number;
        errors[name] = [$"{name} must be a whole number."];
        return null;
    }

    private static bool? Bool(IFormCollection form, string name, Dictionary<string, string[]> errors)
    {
        if (Text(form, name) is not { } value)
            return null;
        if (bool.TryParse(value, out var flag))
            return flag;
        errors[name] = [$"{name} must be true or false."];
        return null;
    }

    private static AppError Invalid(string field, string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });
}
