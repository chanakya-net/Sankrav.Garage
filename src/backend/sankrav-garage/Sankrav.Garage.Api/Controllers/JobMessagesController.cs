using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Messages.Contracts;
using Sankrav.Garage.Application.Features.Messages.Handlers;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>
/// WhatsApp messages to the customer of a job. The server sends them by itself when the job changes. Staff can send
/// one here when that failed, or stop one that still waits. The body names the message and which number staff saw: the
/// number itself, the template and its values come from the server.
/// </summary>
[ApiController]
[Route("api/jobs/{jobId:guid}/messages")]
public sealed class JobMessagesController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> ListMessages(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobMessagesDto>>(new GetJobMessagesQuery(jobId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    /// <summary>A retry with the same message ID returns the first message instead of sending another.</summary>
    [HttpPost]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> SendMessage(
        Guid jobId,
        [FromBody] SendJobMessageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobMessagesDto>>(
            new RequestJobMessageCommand(jobId, request.MessageId, request.Kind, request.RecipientKey),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status202Accepted);
    }

    [HttpPost("{messageId:guid}/stop")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> StopMessage(Guid jobId, Guid messageId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobMessagesDto>>(
            new StopJobMessageCommand(jobId, messageId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

public sealed record SendJobMessageRequest(Guid MessageId, JobMessageKind Kind, string RecipientKey);
