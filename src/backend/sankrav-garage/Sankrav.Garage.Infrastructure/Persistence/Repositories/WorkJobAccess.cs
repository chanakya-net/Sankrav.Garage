using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Locks a job row for a work change and builds the Work tab afterwards. Shared by the work stores.</summary>
internal sealed class WorkJobAccess(GarageDbContext dbContext, ApprovalMessageLookup whatsApp)
{
    private readonly JobQueries _jobQueries = new(dbContext);

    public WorkDtoBuilder Builder { get; } = new(dbContext, whatsApp);

    public async Task<Job?> LockJobAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken)
    {
        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        return job is not null && JobQueries.CanSee(scope, job) ? job : null;
    }

    /// <summary>Locks the job, then checks the revision; any earlier check is only a shortcut.</summary>
    public async Task<ErrorOr<Job>> LockEditableJobAsync(
        WorkshopScope scope,
        Guid jobId,
        int expectedRevision,
        CancellationToken cancellationToken,
        bool delivery = false)
    {
        var job = await LockJobAsync(scope, jobId, cancellationToken);
        if (job is null)
        {
            return GarageErrors.Job.NotFound;
        }

        if (job.Revision != expectedRevision)
        {
            return JobConflicts.RevisionConflict(await _jobQueries.BuildDetailAsync(scope, job, cancellationToken));
        }

        return job.IsClosed || (job.IsWorkComplete && !delivery) ? GarageErrors.Job.Closed : job;
    }

    public async Task<JobWorkDto> BuildWorkAsync(WorkshopScope scope, Job job, CancellationToken cancellationToken)
    {
        var state = await WorkState.LoadAsync(dbContext, scope.WorkshopId, job.Id, track: false, cancellationToken);
        return await Builder.BuildAsync(scope, job, state, cancellationToken);
    }
}
