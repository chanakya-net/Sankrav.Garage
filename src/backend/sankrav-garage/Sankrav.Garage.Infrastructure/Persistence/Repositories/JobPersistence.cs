using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Infrastructure.Persistence.JobBook;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Job writes. Lock order: request_keys → job_number_counters → jobs. Revisioned changes lock the job row
/// with FOR NO KEY UPDATE,
/// then check the revision, then write the change and its history event in the same transaction.
/// </summary>
public sealed class JobPersistence(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    JobMessageTriggers messages) : IJobPersistence
{
    private const int NotePreviewLength = 200;
    private readonly JobQueries _queries = new(dbContext);

    public Task<JobBookDto> ListJobsAsync(
        WorkshopScope scope,
        JobListFilter filter,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _queries.ListJobsAsync(scope, filter, now, cancellationToken);

    public Task<ErrorOr<JobDetailDto>> GetJobAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken) =>
        _queries.GetJobAsync(scope, jobId, cancellationToken);

    public Task<ErrorOr<IReadOnlyList<JobEventDto>>> GetHistoryAsync(
        WorkshopScope scope,
        Guid jobId,
        CancellationToken cancellationToken) =>
        _queries.GetHistoryAsync(scope, jobId, cancellationToken);

    public Task<IReadOnlyList<JobAssigneeDto>> ListAssigneesAsync(Guid workshopId, CancellationToken cancellationToken) =>
        _queries.ListAssigneesAsync(workshopId, cancellationToken);

    public async Task<ErrorOr<OpenJobResult>> OpenJobAsync(OpenJobInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        Guid replayJobId;
        await using (var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken))
        {
            await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
            var claim = await RequestKeyLedger.ClaimAsync(
                dbContext,
                new RequestKeyClaimInput(
                    scope.WorkshopId,
                    Application.Abstractions.Idempotency.RequestKeyScopes.OpenJob,
                    input.RequestKey,
                    input.RequestFingerprint,
                    Guid.NewGuid(),
                    input.Now),
                cancellationToken);

            if (claim.Outcome == RequestKeyClaimOutcome.Mismatch)
            {
                return GarageErrors.Job.RequestKeyReused;
            }

            if (claim.Outcome == RequestKeyClaimOutcome.Claimed)
            {
                // Check after the ledger so pre-upgrade jobs can still replay their original, unpriced request.
                if (input.Intake.RoughEstimatePaise is null)
                {
                    return GarageErrors.Job.InvalidIntake;
                }

                var opened = await OpenClaimedJobAsync(input, claim.ResultId, cancellationToken);
                if (opened.IsError)
                {
                    return opened.Errors;
                }

                var detail = await _queries.BuildDetailAsync(scope, opened.Value, cancellationToken);
                await tx.CommitAsync(cancellationToken);
                return new OpenJobResult(detail, Replayed: false);
            }

            replayJobId = claim.ResultId;
            await tx.CommitAsync(cancellationToken);
        }

        var replay = await GetJobAsync(scope, replayJobId, cancellationToken);
        return replay.IsError ? replay.Errors : new OpenJobResult(replay.Value, Replayed: true);
    }

    public async Task<ErrorOr<JobDetailDto>> ChangeJobAsync(
        JobRevisionedChange change,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var scope = change.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == scope.WorkshopId && j.Id == change.JobId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        // The revision is checked only after the row is locked; any earlier check is just a shortcut.
        if (job.Revision != change.ExpectedRevision)
        {
            return JobConflicts.RevisionConflict(await _queries.BuildDetailAsync(scope, job, cancellationToken));
        }

        if (change.AssigneeToVerify is { } assignee && !await IsActiveMemberAsync(scope.WorkshopId, assignee, cancellationToken))
        {
            return GarageErrors.Job.AssigneeNotFound;
        }

        var intake = await dbContext.JobIntakes
            .AsTracking()
            .SingleAsync(i => i.WorkshopId == scope.WorkshopId && i.JobId == job.Id, cancellationToken);
        var (handoverBefore, wasLocked) = (job.ExpectedHandover, job.IsWorkLocked);
        var applied = change.Apply(job, intake);
        if (applied.IsError)
        {
            return applied.Errors;
        }

        if (applied.Value.Event is { } jobEvent)
        {
            dbContext.JobEvents.Add(jobEvent);
            var cause = new JobMessageCause(scope.MemberId, now);
            await SaveChangeAsync(job, cause, cancellationToken);
            await messages.JobChangedAsync(job, handoverBefore, wasLocked, cause, cancellationToken);
        }

        var detail = await _queries.BuildDetailAsync(scope, job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return detail;
    }

    private async Task SaveChangeAsync(Job job, JobMessageCause cause, CancellationToken cancellationToken)
    {
        // A cancelled job ends its approval request in the same transaction (Stage 5 rule 6), so the customer's
        // link stops working and no answer can arrive for a job that is closed.
        if (job.WorkStatus == JobWorkStatus.Cancelled)
        {
            await WorkApprovalStore.CancelWaitingRequestsAsync(dbContext, job, cause.MemberId, cause.Now, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<ErrorOr<JobNoteDto>> AddNoteAsync(AddJobNoteInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);

        // Concurrent notes may share the lock, but completion cannot race the status check.
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == scope.WorkshopId && j.Id == input.JobId)
            .ForShare()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        if (job.IsWorkComplete)
        {
            var saved = await dbContext.JobNotes.AsNoTracking()
                .SingleOrDefaultAsync(n => n.WorkshopId == scope.WorkshopId && n.Id == input.NoteId, cancellationToken);
            return saved is not null && saved.HasSameContent(input.JobId, input.Body, scope.MemberId)
                ? await _queries.ToNoteDtoAsync(saved, cancellationToken)
                : GarageErrors.Job.Closed;
        }

        var note = JobNote.Create(input.NoteId, job, input.Body, scope.MemberId, input.Now);
        if (note.IsError)
        {
            return note.Errors;
        }

        // The note ID is made on the phone. A retry, even one racing the first attempt, waits on the key
        // and then finds the saved note instead of saving it twice.
        var n = note.Value;
        var inserted = await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO job_notes (id, workshop_id, job_id, body, member_id, created_at)
            VALUES ({n.Id}, {n.WorkshopId}, {n.JobId}, {n.Body}, {n.MemberId}, {n.CreatedAt})
            ON CONFLICT (workshop_id, id) DO NOTHING
            """,
            cancellationToken);
        if (inserted == 0)
        {
            var existing = await dbContext.JobNotes
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkshopId == scope.WorkshopId && x.Id == input.NoteId, cancellationToken);
            return existing is not null && existing.HasSameContent(input.JobId, input.Body, scope.MemberId)
                ? await _queries.ToNoteDtoAsync(existing, cancellationToken)
                : GarageErrors.Job.NoteIdTaken;
        }

        var preview = n.Body.Length > NotePreviewLength ? n.Body[..NotePreviewLength] : n.Body;
        dbContext.JobEvents.Add(JobEvent.Record(
            job,
            JobEventKind.NoteAdded,
            [new JobFieldChange("note", null, preview)],
            scope.MemberId,
            input.Now));
        await dbContext.SaveChangesAsync(cancellationToken);
        var dto = await _queries.ToNoteDtoAsync(n, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    private async Task<ErrorOr<Job>> OpenClaimedJobAsync(OpenJobInput input, Guid jobId, CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        var customer = await dbContext.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.WorkshopId == scope.WorkshopId && c.Id == input.CustomerId, cancellationToken);
        if (customer is null)
        {
            return GarageErrors.Customer.NotFound;
        }

        var vehicle = await dbContext.Vehicles
            .AsNoTracking()
            .SingleOrDefaultAsync(v => v.WorkshopId == scope.WorkshopId && v.Id == input.VehicleId, cancellationToken);
        if (vehicle is null)
        {
            return GarageErrors.Vehicle.NotFound;
        }

        if (input.AssigneeMemberId is { } assignee && !await IsActiveMemberAsync(scope.WorkshopId, assignee, cancellationToken))
        {
            return GarageErrors.Job.AssigneeNotFound;
        }

        var number = await JobNumberCounter.NextAsync(dbContext, scope.WorkshopId, cancellationToken);
        var opened = Job.Open(
            new JobOpenInput(
                jobId,
                number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                customer,
                vehicle,
                input.Intake,
                input.ExpectedHandover,
                input.AssigneeMemberId,
                scope.Actor),
            input.Now);
        if (opened.IsError)
        {
            return opened.Errors;
        }

        dbContext.Jobs.Add(opened.Value.Job);
        dbContext.JobIntakes.Add(opened.Value.Intake);
        dbContext.JobEvents.Add(opened.Value.Event);
        await dbContext.SaveChangesAsync(cancellationToken);
        await messages.JobOpenedAsync(opened.Value.Job, new JobMessageCause(scope.MemberId, input.Now), cancellationToken);
        return opened.Value.Job;
    }

    private Task<bool> IsActiveMemberAsync(Guid workshopId, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.WorkshopMembers
            .AsNoTracking()
            .AnyAsync(
                m => m.WorkshopId == workshopId && m.Id == memberId && m.Status == MembershipStatus.Active,
                cancellationToken);
}
