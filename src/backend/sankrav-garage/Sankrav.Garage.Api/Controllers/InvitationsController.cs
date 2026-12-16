using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Handlers;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
[Route("api/invitations")]
public sealed class InvitationsController(IMessageBus bus) : ControllerBase
{
    [HttpPost("accept")]
    [PublicEndpoint]
    [GarageRateLimit("invitations.accept", limit: 15, windowSeconds: 300)]
    public async Task<IActionResult> Accept(
        [FromBody] AcceptInvitationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<AuthSessionResponse>>(
            new AcceptInvitationCommand(request.Token, request.DisplayName, request.Password),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

public sealed record AcceptInvitationRequest(
    string Token,
    string? DisplayName = null,
    string? Password = null)
{
    public override string ToString() => nameof(AcceptInvitationRequest);
}
