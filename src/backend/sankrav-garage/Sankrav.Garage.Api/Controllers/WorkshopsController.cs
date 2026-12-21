using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Handlers;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
[Route("api/workshops")]
public sealed class WorkshopsController(IMessageBus bus, ICurrentStaffContext currentStaff) : ControllerBase
{
    [HttpPost]
    [RequireSignedIn]
    public async Task<IActionResult> CreateWorkshop(
        [FromBody] CreateWorkshopRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<CreateWorkshopResult>>(
            new CreateWorkshopCommand(
                request.Name,
                request.Phone,
                request.Address,
                request.TimeZone,
                request.DocumentLanguage,
                request.JobAgeingDays)
            {
                RequestKey = request.RequestKey,
            },
            cancellationToken);

        if (result.IsError)
        {
            return ErrorOrActionResultExtensions.ToProblemResult(result.Errors, this);
        }

        return StatusCode(
            result.Value.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created,
            result.Value.Response);
    }

    [HttpGet("{workshopId:guid}")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> GetWorkshop(Guid workshopId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<WorkshopDto>>(
            new GetWorkshopQuery(workshopId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPatch("{workshopId:guid}")]
    [RequireGaragePermission(GarageAction.WorkshopManage)]
    public async Task<IActionResult> UpdateWorkshop(
        Guid workshopId,
        [FromBody] WorkshopProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<WorkshopDto>>(
            new UpdateWorkshopCommand(
                workshopId,
                request.Name,
                request.Phone,
                request.Address,
                request.TimeZone,
                request.DocumentLanguage,
                request.JobAgeingDays),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpGet("{workshopId:guid}/permissions")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public IActionResult GetMyPermissions(Guid workshopId)
    {
        var role = currentStaff.WorkshopRole!.Value;
        var permissions = RolePermissions.GetPermissions(role)
            .Select(p => p.ToString())
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        return Ok(new WorkshopPermissionsResponse(workshopId, role, currentStaff.MemberId, permissions));
    }

    [HttpPost("{workshopId:guid}/invitations")]
    [RequireGaragePermission(GarageAction.StaffManage)]
    public async Task<IActionResult> InviteStaff(
        Guid workshopId,
        [FromBody] InviteStaffRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<StaffInvitationDto>>(
            new InviteStaffCommand(workshopId, request.Email, request.Role),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }

    [HttpDelete("{workshopId:guid}/invitations/{invitationId:guid}")]
    [RequireGaragePermission(GarageAction.StaffManage)]
    public async Task<IActionResult> Withdraw(
        Guid workshopId,
        Guid invitationId,
        [FromServices] Application.Features.Workshops.Abstractions.IWorkshopPersistence persistence,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(persistence);
        var result = await persistence.WithdrawAsync(workshopId, invitationId, currentStaff.StaffUserId, ct);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    [HttpGet("{workshopId:guid}/invitations")]
    [RequireGaragePermission(GarageAction.StaffManage)]
    public async Task<IActionResult> ListInvitations(Guid workshopId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<IReadOnlyList<StaffInvitationDto>>>(
            new ListInvitationsQuery(workshopId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpGet("{workshopId:guid}/members")]
    [RequireGaragePermission(GarageAction.StaffManage)]
    public async Task<IActionResult> ListMembers(Guid workshopId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<IReadOnlyList<WorkshopMemberDto>>>(
            new ListMembersQuery(workshopId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPatch("{workshopId:guid}/members/{memberId:guid}")]
    [RequireGaragePermission(GarageAction.StaffManage)]
    public async Task<IActionResult> ChangeMemberRole(
        Guid workshopId,
        Guid memberId,
        [FromBody] ChangeMemberRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<WorkshopMemberDto>>(
            new ChangeMemberRoleCommand(workshopId, memberId, request.Role),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpDelete("{workshopId:guid}/members/{memberId:guid}")]
    [RequireGaragePermission(GarageAction.StaffManage)]
    public async Task<IActionResult> RemoveMember(
        Guid workshopId,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new RemoveMemberCommand(workshopId, memberId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }
}

public sealed record WorkshopProfileRequest(
    string Name,
    string Phone,
    string Address,
    string? TimeZone = null,
    string? DocumentLanguage = null,
    int? JobAgeingDays = null);

/// <summary>
/// Create-workshop body. RequestKey is optional so older clients keep working; with it, a retry of the same
/// content by the same signed-in user returns the first workshop (200) instead of making another one.
/// </summary>
public sealed record CreateWorkshopRequest(
    string Name,
    string Phone,
    string Address,
    string? TimeZone = null,
    string? DocumentLanguage = null,
    int? JobAgeingDays = null,
    Guid? RequestKey = null);

public sealed record InviteStaffRequest(string Email, WorkshopRole Role);

public sealed record ChangeMemberRoleRequest(WorkshopRole Role);

public sealed record WorkshopPermissionsResponse(
    Guid WorkshopId,
    WorkshopRole Role,
    Guid? MemberId,
    IReadOnlyList<string> Permissions);
