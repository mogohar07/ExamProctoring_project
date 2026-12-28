using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Api.RateLimiting;
using ExamProctoring.Application.AiProctoring;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Api.Controllers;

// The Examora AI service (docs/EXAMORA_AI_INTEGRATION.md). Students (website only): the pre-exam camera check and the
// exam camera; the answer holds the WebSocket address and token of their own session only. Instructors (their exams):
// AI sessions, reset, evidence. The AI service itself: the signed webhook.
[ApiController]
[Route("api")]
public sealed class AiProctoringController(
    AiProctoringService proctoring, AiWebhookService webhooks, IOptions<AiProctoringOptions> options) : ControllerBase
{
    public const string WebhookPath = "/api/ai/events";
    public const string SignatureHeader = "X-Examora-Signature";

    // Starts Program 1 (anti-spoofing, a head turn, face recognition), or returns the active one again.
    [HttpPost("exams/{id}/pre-exam")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [EnableRateLimiting(RateLimitPolicies.FaceCheck)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<AiConnectionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> StartPreExam(string id, CancellationToken ct)
    {
        var result = await proctoring.StartPreExamAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // The result, read by the backend from the AI service. "verified" is what lets the student start the exam.
    [HttpGet("exams/{id}/pre-exam")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<PreExamStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> PreExamStatus(string id, CancellationToken ct)
    {
        var result = await proctoring.PreExamStatusAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Starts Program 2 (exam monitoring) for an open attempt, or returns the active one again. 409 pre_exam_required
    // without a passed pre-exam check. Submitting, the end of the time and a termination stop it.
    [HttpPost("attempts/{id}/monitoring")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [RequireWebExamClient]
    [EnableRateLimiting(RateLimitPolicies.FaceCheck)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<AiConnectionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> StartMonitoring(string id, CancellationToken ct)
    {
        var result = await proctoring.StartMonitoringAsync(id, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Lets a student whose pre-exam check is blocked (3 failed attempts) try again. "reset" is false when there was
    // nothing to reset. Audited.
    [HttpPost("exams/{id}/students/{studentId}/pre-exam/reset")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<PreExamResetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> ResetPreExam(string id, string studentId, CancellationToken ct)
    {
        var result = await proctoring.ResetPreExamAsync(id, studentId, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpGet("exams/{id}/ai-sessions")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<AiSessionListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> ListSessions(string id, [FromQuery] string? studentId, CancellationToken ct)
    {
        var result = await proctoring.ListSessionsAsync(id, studentId, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // The warning's screenshot (JPEG) or video (MP4), decrypted for the exam's instructor. Never cached; audited.
    [HttpGet("incidents/{id}/evidence/{kind}")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [Produces("image/jpeg", "video/mp4")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Evidence(string id, string kind, CancellationToken ct)
    {
        var result = await proctoring.EvidenceAsync(id, kind, ct);
        return result.IsSuccess
            ? File(result.Value!.Content, result.Value.ContentType, result.Value.FileName)
            : this.ToProblem(result.Error!);
    }

    // Called by the AI service only. The HMAC-SHA256 signature of the raw body is the authentication: without a valid one
    // the answer is 401 and nothing is read. A repeated delivery is answered 200 and ignored. A 5xx makes the AI retry.
    [HttpPost("ai/events")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.AiWebhook)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge, "application/problem+json")]
    public async Task<IActionResult> Webhook(CancellationToken ct)
    {
        if (await ReadBodyAsync(options.Value.MaxWebhookBytes, ct) is not { } body)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        return await webhooks.ReceiveAsync(body, Request.Headers[SignatureHeader].ToString(), ct) switch
        {
            AiWebhookOutcome.Accepted or AiWebhookOutcome.Duplicate or AiWebhookOutcome.Ignored => Ok(),
            AiWebhookOutcome.InvalidSignature => StatusCode(StatusCodes.Status401Unauthorized),
            AiWebhookOutcome.NotConfigured => StatusCode(StatusCodes.Status404NotFound),
            _ => StatusCode(StatusCodes.Status400BadRequest),
        };
    }

    // The exact bytes that were signed, or null when there are more than the limit.
    private async Task<byte[]?> ReadBodyAsync(int limit, CancellationToken ct)
    {
        if (Request.ContentLength > limit)
            return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit)
                return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
