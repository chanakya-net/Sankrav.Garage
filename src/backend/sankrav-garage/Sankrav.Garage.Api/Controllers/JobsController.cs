using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Handlers;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
[Route("api/jobs")]
public sealed class JobsController(IMessageBus bus) : ControllerBase
{
    /// <summary>The job book. Mechanics see only jobs assigned to them.</summary>
    [HttpGet]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> ListJobs(
        [FromQuery] string? status,
        [FromQuery] string? assigned,
        [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobBookDto>>(
            new ListJobsQuery(status, assigned, search),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpGet("assignees")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> ListAssignees(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<IReadOnlyList<JobAssigneeDto>>>(
            new ListJobAssigneesQuery(),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    /// <summary>Opens a job. A retry with the same request key returns the same job (200) instead of opening another.</summary>
    [HttpPost]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> OpenJob([FromBody] OpenJobRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<OpenJobResult>>(
            new OpenJobCommand(
                request.RequestKey,
                request.CustomerId,
                request.VehicleId,
                request.Intake,
                request.ExpectedHandover,
                request.AssigneeMemberId),
            cancellationToken);

        if (result.IsError)
        {
            return ErrorOrActionResultExtensions.ToProblemResult(result.Errors, this);
        }

        return StatusCode(
            result.Value.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created,
            result.Value.Job);
    }

    [HttpGet("{jobId:guid}")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> GetJob(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobDetailDto>>(new GetJobQuery(jobId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpGet("{jobId:guid}/history")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> GetJobHistory(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<IReadOnlyList<JobEventDto>>>(
            new GetJobHistoryQuery(jobId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPatch("{jobId:guid}/intake")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> ChangeIntake(
        Guid jobId,
        [FromBody] ChangeJobIntakeRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobDetailDto>>(
            new ChangeJobIntakeCommand(jobId, request.ExpectedRevision, request.Intake, request.ExpectedHandover),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    /// <summary>Changes work status and/or the reason for delay. Which moves are allowed depends on role.</summary>
    [HttpPost("{jobId:guid}/status")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> ChangeStatus(
        Guid jobId,
        [FromBody] ChangeJobStatusRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobDetailDto>>(
            new ChangeJobStatusCommand(jobId, request.ExpectedRevision, request.Status, request.DelayReason),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPut("{jobId:guid}/assignment")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> AssignJob(
        Guid jobId,
        [FromBody] AssignJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobDetailDto>>(
            new AssignJobCommand(jobId, request.ExpectedRevision, request.MemberId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    /// <summary>Adds a note. The note ID is made on the phone; no revision is needed and the revision is not raised.</summary>
    [HttpPost("{jobId:guid}/notes")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> AddNote(
        Guid jobId,
        [FromBody] AddJobNoteRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<JobNoteDto>>(
            new AddJobNoteCommand(jobId, request.NoteId, request.Body),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }
}

/// <summary>
/// Implemented by every request body that changes a job's status, intake, lines or assignment.
/// JobRevisionGatePolicyTests walks the job routes to prove each such route takes one.
/// </summary>
public interface IRevisionedJobRequest
{
    int ExpectedRevision { get; }
}

public sealed record OpenJobRequest(
    Guid RequestKey,
    Guid CustomerId,
    Guid VehicleId,
    JobIntakeDto? Intake = null,
    DateOnly? ExpectedHandover = null,
    Guid? AssigneeMemberId = null);

public sealed record ChangeJobIntakeRequest(int ExpectedRevision, JobIntakeDto Intake, DateOnly? ExpectedHandover = null)
    : IRevisionedJobRequest;

public sealed record ChangeJobStatusRequest(
    int ExpectedRevision,
    JobWorkStatus Status,
    JobDelayReason? DelayReason = null) : IRevisionedJobRequest;

public sealed record AssignJobRequest(int ExpectedRevision, Guid? MemberId) : IRevisionedJobRequest;

public sealed record AddJobNoteRequest(Guid NoteId, string Body);
