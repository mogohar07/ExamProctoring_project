using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.CodeExecution;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.Controllers;

// Running code in the separate code-execution service. Students: their open attempt, visible tests, website only.
// Instructors: their own questions, every test.
[ApiController]
[Route("api")]
public sealed class CodeExecutionController(CodeRunService codeRuns) : ControllerBase
{
    // Whether running code is available (the editor hides "Run" when it is not).
    [HttpGet("code-execution/status")]
    [ProducesResponseType<CodeExecutionStatusResponse>(StatusCodes.Status200OK)]
    public IActionResult Status() => Ok(codeRuns.Status());

    [HttpPost("attempts/{id}/answers/{questionId}/run")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [EnableRateLimiting(RateLimitPolicies.CodeRun)]
    [ProducesResponseType<CodeRunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> RunForStudent(string id, string questionId, CodeRunRequestBody request, CancellationToken ct)
    {
        var result = await codeRuns.RunForStudentAsync(id, questionId, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPost("questions/{id}/run")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [EnableRateLimiting(RateLimitPolicies.CodeRun)]
    [ProducesResponseType<CodeRunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> RunForInstructor(string id, CodeRunRequestBody request, CancellationToken ct)
    {
        var result = await codeRuns.RunForInstructorAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }
}
