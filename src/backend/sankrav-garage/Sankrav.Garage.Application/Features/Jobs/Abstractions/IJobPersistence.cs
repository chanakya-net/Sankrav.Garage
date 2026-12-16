using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Jobs.Abstractions;

public sealed record OpenJobInput(
    WorkshopScope Scope,
    Guid RequestKey,
    string RequestFingerprint,
    Guid CustomerId,
    Guid VehicleId,
    JobIntakeDetails Intake,
    DateOnly? ExpectedHandover,
    Guid? AssigneeMemberId,
    DateTimeOffset Now);

/// <summary>
/// A change that must pass the revision gate: the job row is locked first, then the expected revision is checked,
/// then the change is applied and its history event is written in the same transaction.
/// </summary>
public sealed record JobRevisionedChange(
    WorkshopScope Scope,
    Guid JobId,
    int ExpectedRevision,
    Func<Job, JobIntake, ErrorOr<JobChange>> Apply,
    Guid? AssigneeToVerify = null);

public sealed record AddJobNoteInput(WorkshopScope Scope, Guid JobId, Guid NoteId, string Body, DateTimeOffset Now);

public sealed record JobListFilter(
    IReadOnlyList<JobWorkStatus> Statuses,
    JobAssignedFilter Assigned,
    Guid? AssignedMemberId,
    string? Search);

public enum JobAssignedFilter
{
    Any = 0,
    Member = 1,
    Unassigned = 2,
}

public interface IJobPersistence
{
    Task<ErrorOr<OpenJobResult>> OpenJobAsync(OpenJobInput input, CancellationToken cancellationToken);

    Task<ErrorOr<JobDetailDto>> ChangeJobAsync(
        JobRevisionedChange change,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<JobNoteDto>> AddNoteAsync(AddJobNoteInput input, CancellationToken cancellationToken);

    Task<JobBookDto> ListJobsAsync(
        WorkshopScope scope,
        JobListFilter filter,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<JobDetailDto>> GetJobAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken);

    Task<ErrorOr<IReadOnlyList<JobEventDto>>> GetHistoryAsync(
        WorkshopScope scope,
        Guid jobId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<JobAssigneeDto>> ListAssigneesAsync(Guid workshopId, CancellationToken cancellationToken);
}
