using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Application.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamProctoring.Api.Controllers;

// The settings an Admin changes from the dashboard. A change applies at once, without restarting the site.
[ApiController]
[Route("api/admin/settings")]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminSettingsController(SystemSettingsService settings) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<SystemSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await settings.GetAsync(ct));

    // faceVerificationMaxAttempts: 1 to 10. Audited.
    [HttpPut]
    [ProducesResponseType<SystemSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> Update(UpdateSystemSettingsRequest request, CancellationToken ct)
    {
        var result = await settings.UpdateAsync(request, ct);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }
}
