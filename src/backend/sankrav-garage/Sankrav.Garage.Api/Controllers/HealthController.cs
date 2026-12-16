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
}
