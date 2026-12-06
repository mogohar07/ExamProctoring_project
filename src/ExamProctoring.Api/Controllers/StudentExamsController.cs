using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Grading;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamProctoring.Api.Controllers;

// The student's exams and taking an exam. Students only. Listing and reading exam details works from any client (so the
// mobile app can show what is coming); starting, reading and answering an attempt works on the website only.
// Routes follow the list the mobile app already expects (core/network/missing_endpoints.dart).
[ApiController]
[Route("api")]
[Authorize(Policy = AuthorizationPolicies.StudentOnly)]
public sealed class StudentExamsController(
    StudentExamService studentExams, AttemptService attempts, StudentResultService results, PerformanceService performance) : ControllerBase
{
    // filter: all (default), upcoming, available, completed, missed.
    [HttpGet("student/exams")]
    [ProducesResponseType<StudentExamListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> List([FromQuery] StudentExamListQuery query, CancellationToken ct)
    {
        var result = await studentExams.ListAsync(query, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("student/exams/{id}")]
    [ProducesResponseType<StudentExamResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Get(string id, CancellationToken ct)
    {
        var result = await studentExams.GetAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Starts the attempt, or resumes the one already started.
    [HttpPost("exams/{id}/attempts")]
    [RequireWebExamClient]
    [ProducesResponseType<StudentAttemptResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Start(string id, CancellationToken ct)
    {
        var result = await attempts.StartAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("attempts/{id}")]
    [RequireWebExamClient]
    [ProducesResponseType<StudentAttemptResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetAttempt(string id, CancellationToken ct)
    {
        var result = await attempts.GetAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Server time and remaining seconds, for the countdown.
    [HttpGet("attempts/{id}/time")]
    [RequireWebExamClient]
    [ProducesResponseType<AttemptTimeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetTime(string id, CancellationToken ct)
    {
        var result = await attempts.GetTimeAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Autosave: replaces the answer to one question.
    [HttpPut("attempts/{id}/answers/{questionId}")]
    [RequireWebExamClient]
    [ProducesResponseType<SaveAnswerResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> SaveAnswer(string id, string questionId, SaveAnswerRequest request, CancellationToken ct)
    {
        var result = await attempts.SaveAnswerAsync(id, questionId, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Remembers the question the student is on (for resuming). With back navigation off, earlier questions lock.
    [HttpPut("attempts/{id}/progress")]
    [RequireWebExamClient]
    [ProducesResponseType<AttemptTimeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> SaveProgress(string id, SaveProgressRequest request, CancellationToken ct)
    {
        var result = await attempts.SaveProgressAsync(id, request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPost("attempts/{id}/submit")]
    [RequireWebExamClient]
    [ProducesResponseType<AttemptTimeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Submit(string id, CancellationToken ct)
    {
        var result = await attempts.SubmitAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Released results only (after the instructor's release, MCQ-only exams included; U-11). Any client.
    [HttpGet("me/results")]
    [ProducesResponseType<StudentResultListResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MyResults(CancellationToken ct)
    {
        var result = await results.ListAsync(ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("attempts/{id}/result")]
    [ProducesResponseType<StudentResultResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Result(string id, CancellationToken ct)
    {
        var result = await results.GetAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Scores over time and per subject, from the visible results. Any client (web and mobile).
    [HttpGet("me/performance")]
    [ProducesResponseType<StudentPerformanceResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MyPerformance(CancellationToken ct)
    {
        var result = await performance.GetAsync(ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }
}
