using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Application.Exams;
using ExamProctoring.Application.Exams.WordImport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamProctoring.Api.Controllers;

// Exam settings, assignments, question order and the two-step Word import used by the React dashboard. Instructors only.
[ApiController]
[Route("api")]
[Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
public sealed class ExamAuthoringController(
    ExamService examService, QuestionService questionService, ExamAssignmentService assignmentService,
    QuestionImportService importService) : ControllerBase
{
    // Subject, planned total, instructions, pass mark, randomization and back navigation. Before the exam starts.
    [HttpPut("exams/{id}/settings")]
    [ProducesResponseType<ExamResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> UpdateSettings(string id, ExamSettingsRequest request, CancellationToken ct)
    {
        var result = await examService.UpdateSettingsAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}/assignments")]
    [ProducesResponseType<ExamAssignmentsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetAssignments(string id, CancellationToken ct)
    {
        var result = await assignmentService.GetAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Replaces the students and groups assigned to the exam. Until the exam ends.
    [HttpPut("exams/{id}/assignments")]
    [ProducesResponseType<ExamAssignmentsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> ReplaceAssignments(string id, ExamAssignmentsRequest request, CancellationToken ct)
    {
        var result = await assignmentService.ReplaceAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // The complete new order: every question id of the exam exactly once.
    [HttpPut("exams/{examId}/questions/order")]
    [ProducesResponseType<QuestionListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Reorder(string examId, QuestionOrderRequest request, CancellationToken ct)
    {
        var result = await questionService.ReorderAsync(examId, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Word import step 1: reads the uploaded .docx (form field "file", at most 10 MB) and returns the questions found,
    // with any problems. Nothing is saved.
    [HttpPost("questions/import/preview")]
    [Consumes("multipart/form-data")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimiting.RateLimitPolicies.DocxImport)]
    [RequestSizeLimit(QuestionImportLimits.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = QuestionImportLimits.MaxRequestBytes)]
    [ProducesResponseType<QuestionImportPreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge, "application/problem+json")]
    public async Task<IActionResult> PreviewImport(IFormFile? file, CancellationToken ct)
    {
        if (file is { Length: > QuestionImportLimits.MaxFileBytes })
            return this.PayloadTooLarge("The file is larger than 10 MB.");

        await using var content = file?.OpenReadStream();
        var result = await importService.PreviewAsync(content, file?.FileName, file?.Length ?? 0, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Word import step 2: saves the reviewed questions at the end of the exam, all or none.
    [HttpPost("exams/{examId}/questions/import")]
    [ProducesResponseType<QuestionListResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> ConfirmImport(string examId, QuestionImportRequest request, CancellationToken ct)
    {
        var result = await questionService.ImportAsync(examId, request, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }
}
