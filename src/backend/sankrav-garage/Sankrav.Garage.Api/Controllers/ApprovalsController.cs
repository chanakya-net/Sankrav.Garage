using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Approvals.Handlers;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>
/// Staff side of approvals. Sending emails the link to the customer only: no response here carries the link or
/// its token.
/// </summary>
[ApiController]
public sealed class ApprovalsController(IMessageBus bus) : ControllerBase
{
    [HttpPost("api/estimates/{documentId:guid}/approval-requests")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> SendRequest(Guid documentId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(new SendApprovalRequestCommand(documentId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/approval-requests/{requestId:guid}/resend")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> ResendRequest(Guid requestId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(new ResendApprovalRequestCommand(requestId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpDelete("api/approval-requests/{requestId:guid}")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> CancelRequest(Guid requestId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(new CancelApprovalRequestCommand(requestId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/estimates/{documentId:guid}/approval")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> RecordApproval(
        Guid documentId,
        [FromBody] RecordApprovalRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(
            new RecordStaffApprovalCommand(
                documentId,
                request.ApprovedByName,
                request.Method,
                request.EvidenceNote,
                request.Items ?? []),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpGet("api/alerts")]
    [RequireSignedIn]
    public async Task<IActionResult> ListAlerts(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<StaffAlertsDto>>(new ListStaffAlertsQuery(), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/alerts/{alertId:guid}/read")]
    [RequireSignedIn]
    public async Task<IActionResult> MarkRead(Guid alertId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(new MarkStaffAlertsReadCommand(alertId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    [HttpPost("api/alerts/read")]
    [RequireSignedIn]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(new MarkStaffAlertsReadCommand(null), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }
}

public sealed record RecordApprovalRequest(
    string ApprovedByName,
    ApprovalMethod Method,
    string? EvidenceNote,
    IReadOnlyList<StaffItemDecision>? Items);
