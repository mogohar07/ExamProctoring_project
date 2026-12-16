using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.Proctoring;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.Controllers;

// Proctoring. Students (website only): consent, events, heartbeat. Instructors (their exams): incidents, integrity and
// collusion.
[ApiController]
[Route("api")]
public sealed class ProctoringController(ProctoringService proctoring, CollusionService collusion, ProctoringFrameService frames) : ControllerBase
{
    [HttpPost("exams/{id}/consent")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [ProducesResponseType<ConsentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Consent(string id, ConsentRequest request, CancellationToken ct)
    {
        var result = await proctoring.ConsentAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // A browser-detected event. The answer carries the warning count and whether the attempt was terminated.
    [HttpPost("attempts/{id}/events")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [ProducesResponseType<ProctoringStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> RecordEvent(string id, ProctoringEventRequest request, CancellationToken ct)
    {
        var result = await proctoring.RecordEventAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Exam monitoring: one webcam frame (multipart "photo", JPEG or PNG, at most 2 MB). The AI service looks at it; an
    // incident is recorded only when several frames in a row show it. The frame is not stored. 503 when the AI service
    // is off or down: the exam continues and nothing is recorded against the student.
    [HttpPost("attempts/{id}/frames")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [EnableRateLimiting(RateLimitPolicies.ProctoringFrame)]
    [DisableFormValueBinding]
    [RequestSizeLimit(FaceController.PhotoFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = FaceController.PhotoFormMaxBytes, MemoryBufferThreshold = (int)FaceController.PhotoFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<ProctoringFrameResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Frame(string id, CancellationToken ct)
    {
        var (photo, problem) = await FacePhotoForm.ReadAsync(this, ct);
        if (problem is not null)
            return problem;
        var result = await frames.AnalyzeAsync(id, photo, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPost("attempts/{id}/heartbeat")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [ProducesResponseType<ProctoringStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Heartbeat(string id, CancellationToken ct)
    {
        var result = await proctoring.HeartbeatAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("incidents")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<IncidentListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> ListIncidents([FromQuery] IncidentListQuery query, CancellationToken ct)
    {
        var result = await proctoring.ListIncidentsAsync(query, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("incidents/{id}")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<IncidentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetIncident(string id, CancellationToken ct)
    {
        var result = await proctoring.GetIncidentAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPut("incidents/{id}/decision")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<IncidentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Decide(string id, IncidentDecisionRequest request, CancellationToken ct)
    {
        var result = await proctoring.DecideAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}/integrity")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<ExamIntegrityResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Integrity(string id, CancellationToken ct)
    {
        var result = await proctoring.IntegrityAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // FR-31: pairs of students whose essay or code answers are unusually similar. After the exam has ended; advisory.
    [HttpGet("exams/{id}/collusion")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<ExamCollusionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Collusion(string id, CancellationToken ct)
    {
        var result = await collusion.ReportAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }
}
