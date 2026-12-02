using MEPBMmanager.Api.Auth;
using MEPBMmanager.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MEPBMmanager.Api.Controllers;

// Disparo manual del job diario (solo test_admin). Útil para verificar sin esperar a las 11:00.
[ApiController]
[Route("api/jobs")]
public class JobsController : ControllerBase
{
    [HttpPost("run-daily")]
    [Authorize(Roles = Roles.TestAdmin)]
    public async Task<IActionResult> RunDaily([FromServices] DailyJobService jobs)
    {
        await jobs.RunOnceAsync();
        return Ok(new { message = "Daily jobs executed" });
    }
}
