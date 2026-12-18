using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Security;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController : ControllerBase
{
    [HttpGet]
    [PublicEndpoint]
    public IActionResult Get() => Ok(new { status = "ok" });

    [HttpGet("live")]
    [PublicEndpoint]
    public IActionResult Live() => Ok(new { status = "live" });

    [HttpGet("ready")]
    [PublicEndpoint]
    public async Task<IActionResult> Ready([FromServices] GarageDbContext database, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(database);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        return await database.Database.CanConnectAsync(timeout.Token)
            ? Ok(new { status = "ready" })
            : StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
