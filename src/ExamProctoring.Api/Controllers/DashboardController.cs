using ExamProctoring.Api.Authorization;
using ExamProctoring.Application.Dashboards;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamProctoring.Api.Controllers;

// Home-screen counts for each role. Web and mobile.
[ApiController]
[Route("api")]
public sealed class DashboardController(DashboardService dashboards) : ControllerBase
{
    [HttpGet("admin/dashboard")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [ProducesResponseType<AdminDashboardResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Admin(CancellationToken ct) => Ok(await dashboards.AdminAsync(ct));

    [HttpGet("instructor/dashboard")]
    [Authorize(Policy = AuthorizationPolicies.InstructorOnly)]
    [ProducesResponseType<InstructorDashboardResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Instructor(CancellationToken ct) => Ok(await dashboards.InstructorAsync(ct));

    [HttpGet("student/dashboard")]
    [Authorize(Policy = AuthorizationPolicies.StudentOnly)]
    [ProducesResponseType<StudentDashboardResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Student(CancellationToken ct) => Ok(await dashboards.StudentAsync(ct));
}
