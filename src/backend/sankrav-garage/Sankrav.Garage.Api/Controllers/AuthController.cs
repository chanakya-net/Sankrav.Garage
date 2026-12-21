using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(IMessageBus bus) : ControllerBase
{
    [HttpPost("refresh")]
    [PublicEndpoint]
    [GarageRateLimit("auth.refresh", limit: 30, windowSeconds: 300)]
    public async Task<IActionResult> Refresh(
        [FromBody] RefreshRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<AuthSessionResponse>>(
            new RefreshSessionCommand(request.RefreshToken, request.WorkshopId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("sign-out")]
    [PublicEndpoint]
    [GarageRateLimit("auth.sign-out", limit: 60, windowSeconds: 300)]
    public async Task<IActionResult> SignOut(
        [FromBody] SignOutRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new SignOutCommand(request?.RefreshToken, request?.SignOutToken),
            cancellationToken);
        return result.IsError ? result.ToActionResult(this) : Ok(new { centralSignOut = "pending" });
    }

    [HttpGet("me")]
    [RequireSignedIn]
    public async Task<IActionResult> GetCurrentStaff(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<CurrentStaffResponse>>(
            new GetCurrentStaffQuery(),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

public sealed record RefreshRequest(string RefreshToken, Guid? WorkshopId = null)
{
    public override string ToString() => nameof(RefreshRequest);
}

public sealed record SignOutRequest(string? RefreshToken = null, string? SignOutToken = null)
{
    public override string ToString() => nameof(SignOutRequest);
}
