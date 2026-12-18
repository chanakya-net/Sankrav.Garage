using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Features.Push.Handlers;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>
/// Push registration for the Android app (Stage 3, S3-05). The staff user, member and session always come from the
/// authenticated session; the body only names the installation, the binding and the workshop it expects.
/// </summary>
[ApiController]
[Route("api/devices/push-token")]
public sealed class DevicesController(IMessageBus bus) : ControllerBase
{
    /// <summary>Binds this installation to the caller in their active workshop, replacing any earlier binding.</summary>
    [HttpPost]
    [RequireSignedIn]
    [GarageRateLimit("devices.push-token", limit: 60, windowSeconds: 300)]
    public async Task<IActionResult> Register([FromBody] RegisterPushTokenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new RegisterPushTokenCommand(request.Token, request.Platform, request.InstallationId, request.WorkshopId, request.BindingId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    /// <summary>Removes the binding only if it is still this one; 204 whether or not anything matched.</summary>
    [HttpDelete]
    [RequireSignedIn]
    [GarageRateLimit("devices.push-token", limit: 60, windowSeconds: 300)]
    public async Task<IActionResult> Unregister([FromBody] UnregisterPushTokenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new UnregisterPushTokenCommand(request.InstallationId, request.BindingId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }
}

public sealed record RegisterPushTokenRequest(
    string? Token,
    string? Platform,
    Guid InstallationId,
    Guid WorkshopId,
    Guid BindingId)
{
    // The FCM token is a secret: never print it.
    public override string ToString() => nameof(RegisterPushTokenRequest);
}

public sealed record UnregisterPushTokenRequest(Guid InstallationId, Guid BindingId)
{
    public override string ToString() => nameof(UnregisterPushTokenRequest);
}
