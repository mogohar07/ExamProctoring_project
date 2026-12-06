using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Application.Grading;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamProctoring.Api.Controllers;

// Instructors: attempts at their exams, review, marking, results release and the exam report. Web and mobile.
[ApiController]
[Route("api")]
[Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
public sealed class GradingController(InstructorGradingService grading) : ControllerBase
{
    [HttpGet("exams/{id}/attempts")]
    [ProducesResponseType<InstructorAttemptListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> List(string id, CancellationToken ct)
    {
        var result = await grading.ListAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("attempts/{id}/review")]
    [ProducesResponseType<AttemptReviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Review(string id, CancellationToken ct)
    {
        var result = await grading.ReviewAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPut("attempts/{id}/answers/{questionId}/marks")]
    [ProducesResponseType<MarkAnswerResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Mark(string id, string questionId, MarkAnswerRequest request, CancellationToken ct)
    {
        var result = await grading.MarkAsync(id, questionId, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPost("exams/{id}/results/release")]
    [ProducesResponseType<ResultsReleaseResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Release(string id, CancellationToken ct)
    {
        var result = await grading.ReleaseAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}/report")]
    [ProducesResponseType<ExamReportResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Report(string id, CancellationToken ct)
    {
        var result = await grading.ReportAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}/report/attempts.csv")]
    [Produces("text/csv")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "text/csv")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> ExportCsv(string id, CancellationToken ct)
    {
        var result = await grading.ExportCsvAsync(id, ct);
        return result.IsSuccess ? File(result.Value.Content, "text/csv; charset=utf-8", result.Value.FileName) : this.ToProblem(result.Error!);
    }
}
