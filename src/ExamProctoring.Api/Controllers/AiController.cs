using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.Ai;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamProctoring.Api.Controllers;

// AI features. Instructors only. Each reports honestly whether a real provider is configured.
[ApiController]
[Route("api")]
[Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
public sealed class AiController(StarterCodeService starterCode) : ControllerBase
{
    [HttpGet("ai/status")]
    [ProducesResponseType<AiStatusResponse>(StatusCodes.Status200OK)]
    public IActionResult Status() => Ok(starterCode.Status());

    // A starter-code suggestion for one language of a code question. Not saved.
    [HttpPost("questions/{id}/starter-code")]
    [EnableRateLimiting(RateLimitPolicies.AiGenerate)]
    [ProducesResponseType<StarterCodeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> GenerateStarterCode(string id, GenerateStarterCodeRequest request, CancellationToken ct)
    {
        var result = await starterCode.GenerateAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }
}
