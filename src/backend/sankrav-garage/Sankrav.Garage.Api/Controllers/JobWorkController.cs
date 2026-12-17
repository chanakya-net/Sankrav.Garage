using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Application.Features.Work.Handlers;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>
/// The Work tab: lines, what was used, estimates, completion and delivery. Mechanics reach only jobs they can see;
/// prices are left out for them when the owner hides prices.
/// </summary>
[ApiController]
public sealed class JobWorkController(IMessageBus bus) : ControllerBase
{
    [HttpGet("api/jobs/{jobId:guid}/work")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> GetWork(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(new GetJobWorkQuery(jobId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/jobs/{jobId:guid}/lines")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> AddLine(Guid jobId, [FromBody] JobLineRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(
            new AddJobLineCommand(jobId, request.ExpectedRevision, request.ToFields()),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPatch("api/jobs/{jobId:guid}/lines/{lineId:guid}")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> UpdateLine(
        Guid jobId,
        Guid lineId,
        [FromBody] JobLineRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(
            new UpdateJobLineCommand(jobId, lineId, request.ExpectedRevision, request.ToFields()),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpDelete("api/jobs/{jobId:guid}/lines/{lineId:guid}")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> RemoveLine(
        Guid jobId,
        Guid lineId,
        [FromBody] RevisionOnlyRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(
            new RemoveJobLineCommand(jobId, lineId, request.ExpectedRevision),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/jobs/{jobId:guid}/lines/{lineId:guid}/entries")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> RecordEntry(
        Guid jobId,
        Guid lineId,
        [FromBody] WorkEntryRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(
            new RecordWorkEntryCommand(
                jobId,
                lineId,
                request.EntryId,
                request.Quantity,
                request.Kind,
                request.Reason,
                request.ConfirmDeclined),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/jobs/{jobId:guid}/estimates")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> CreateEstimate(
        Guid jobId,
        [FromBody] CreateEstimateRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<WorkDocumentResult>>(
            new CreateEstimateCommand(jobId, request.ExpectedRevision, request.RequestKey, request.Language),
            cancellationToken);
        return ToDocumentResult(result);
    }

    [HttpPost("api/jobs/{jobId:guid}/completion")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> Complete(
        Guid jobId,
        [FromBody] CompleteJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<WorkDocumentResult>>(
            new CompleteJobCommand(
                jobId,
                request.ExpectedRevision,
                request.RequestKey,
                request.Language,
                request.DifferenceReason,
                request.ExternalBillNumber),
            cancellationToken);
        return ToDocumentResult(result);
    }

    [HttpPost("api/jobs/{jobId:guid}/delivery")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> Deliver(
        Guid jobId,
        [FromBody] DeliverJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobWorkDto>>(
            new DeliverJobCommand(jobId, request.ExpectedRevision, request.ExternalBillNumber),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    private IActionResult ToDocumentResult(ErrorOr<WorkDocumentResult> result)
    {
        if (result.IsError)
        {
            return ErrorOrActionResultExtensions.ToProblemResult(result.Errors, this);
        }

        var status = result.Value.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created;
        return StatusCode(status, result.Value);
    }
}

public sealed record JobLineRequest(
    int ExpectedRevision,
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    string Quantity,
    long? UnitPricePaise = null,
    Guid? FavouriteId = null) : IRevisionedJobRequest
{
    public JobLineFields ToFields() =>
        new(Kind, Description, ReasonNeeded, ImpactIfNotDone, Unit, Quantity, UnitPricePaise, FavouriteId);
}

public sealed record RevisionOnlyRequest(int ExpectedRevision) : IRevisionedJobRequest;

public sealed record WorkEntryRequest(
    Guid EntryId,
    string Quantity,
    WorkEntryKind Kind = WorkEntryKind.Used,
    string? Reason = null,
    bool ConfirmDeclined = false);

public sealed record CreateEstimateRequest(int ExpectedRevision, Guid RequestKey, string? Language = null)
    : IRevisionedJobRequest;

public sealed record CompleteJobRequest(
    int ExpectedRevision,
    Guid RequestKey,
    string? Language = null,
    string? DifferenceReason = null,
    string? ExternalBillNumber = null) : IRevisionedJobRequest;

public sealed record DeliverJobRequest(int ExpectedRevision, string? ExternalBillNumber = null) : IRevisionedJobRequest;
