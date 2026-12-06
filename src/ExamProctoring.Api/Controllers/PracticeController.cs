using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Practice;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.Controllers;

// Sprint 3 AI self-assessment, for students on any client (website or mobile app): upload a lecture (PDF or Word .docx),
// generate a practice exam from it, take it and see the result at once. Practice exams are separate from official exams
// (no assignment, no proctoring, not in the official results) and private to the student: another student's ids are 404.
[ApiController]
[Route("api/practice")]
[Authorize(Policy = AuthorizationPolicies.StudentOnly)]
public sealed class PracticeController(PracticeService practice) : ControllerBase
{
    // The file plus the title and the multipart framing.
    private const long LectureFormMaxBytes = PracticeOptions.MaxLectureBytes + 64 * 1024;

    [HttpGet("lectures")]
    [ProducesResponseType<IReadOnlyList<LectureResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListLectures(CancellationToken ct) => Respond(await practice.ListLecturesAsync(ct));

    // multipart/form-data: file (PDF or .docx, at most 10 MB), title (optional). Only the text is kept, never the file.
    [HttpPost("lectures")]
    [EnableRateLimiting(RateLimitPolicies.LectureUpload)]
    [DisableFormValueBinding]
    [RequestSizeLimit(LectureFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = LectureFormMaxBytes, MemoryBufferThreshold = 1024 * 1024)]
    [ProducesResponseType<LectureResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public async Task<IActionResult> UploadLecture(CancellationToken ct)
    {
        if (!Request.HasFormContentType)
            return this.ToProblem(FormError("The request must be multipart/form-data with a file field."));
        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            return this.ToProblem(FormError("The form could not be read."));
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

        var result = await practice.UploadLectureAsync(uploaded, form.TryGetValue("title", out var title) ? title.ToString() : null, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    [HttpDelete("lectures/{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> DeleteLecture(string id, CancellationToken ct)
    {
        var result = await practice.DeleteLectureAsync(id, ct);
        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    [HttpGet("exams")]
    [ProducesResponseType<PracticeExamListResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListExams([FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Respond(await practice.ListExamsAsync(page, pageSize, ct));

    // Queues a generation: 202 with status Pending. Poll GET /api/practice/exams/{id} until Ready or Failed.
    [HttpPost("exams")]
    [EnableRateLimiting(RateLimitPolicies.AiGenerate)]
    [ProducesResponseType<PracticeExamResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> CreateExam(CreatePracticeExamRequest request, CancellationToken ct)
    {
        var result = await practice.CreateExamAsync(request, ct);
        return result.IsSuccess
            ? AcceptedAtAction(nameof(GetExam), new { id = result.Value!.Id }, result.Value)
            : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<PracticeExamResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetExam(string id, CancellationToken ct) => Respond(await practice.GetExamAsync(id, ct));

    [HttpDelete("exams/{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> DeleteExam(string id, CancellationToken ct)
    {
        var result = await practice.DeleteExamAsync(id, ct);
        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}/attempts")]
    [ProducesResponseType<IReadOnlyList<PracticeAttemptSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> ListAttempts(string id, CancellationToken ct) => Respond(await practice.ListAttemptsAsync(id, ct));

    // Grades at once: 201 with the score, the correct options and the explanations.
    [HttpPost("exams/{id}/attempts")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<PracticeAttemptResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Submit(string id, PracticeSubmissionRequest request, CancellationToken ct)
    {
        var result = await practice.SubmitAsync(id, request, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}/attempts/{attemptId}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<PracticeAttemptResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetAttempt(string id, string attemptId, CancellationToken ct) =>
        Respond(await practice.GetAttemptAsync(id, attemptId, ct));

    private IActionResult Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);

    private static AppError FormError(string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { ["file"] = [message] });
}
