using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Answers staff record for the customer (phone, in person, message), and the save path shared with the online page.</summary>
internal sealed class WorkApprovalStore(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    ApprovalMessageLookup whatsApp)
{
    private readonly WorkJobAccess _access = new(dbContext, whatsApp);

    public async Task<ErrorOr<JobWorkDto>> RecordStaffApprovalAsync(
        RecordStaffApprovalInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var target = await LockStaffTargetAsync(scope, input.DocumentId, cancellationToken);
        if (target.IsError)
        {
            return target.Errors;
        }

        var (job, document, estimateLines) = target.Value;
        var decisions = MatchDecisions(estimateLines, input.Items);
        if (decisions.IsError)
        {
            return decisions.Errors;
        }

        var request = await OpenRequestForAsync(dbContext, job, cancellationToken);
        var created = Approval.Create(
            new ApprovalCreateInput(
                scope.WorkshopId,
                job.Id,
                document.Id,
                request?.DocumentId == document.Id ? request.Id : null,
                input.ApprovedByName,
                input.Method,
                null,
                input.EvidenceNote,
                scope.MemberId),
            decisions.Value,
            new ApprovalEvidence(null, null, null, ApprovalConcern.None),
            input.Now);
        if (created.IsError)
        {
            return created.Errors;
        }

        var (approval, lines) = created.Value;
        await SettleOpenRequestAsync(job, request, approval, scope.MemberId, cancellationToken);
        var saved = await SaveAnswerAsync(dbContext, job, approval, lines, scope.MemberId, cancellationToken);
        if (saved.IsError)
        {
            return saved.Errors;
        }

        var dto = await _access.BuildWorkAsync(scope, job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    /// <summary>
    /// Locks the job and checks the caller can see it before reading anything about the version, so "not the latest"
    /// or "already answered" is decided under the same lock a newer estimate or an online answer takes. Every item
    /// asked about must carry its reasons (S5-2), as on the online page.
    /// </summary>
    private async Task<ErrorOr<(Job Job, DocumentVersion Document, List<EstimateLine> Lines)>> LockStaffTargetAsync(
        WorkshopScope scope,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var jobId = await dbContext.DocumentVersions
            .AsNoTracking()
            .Where(d => d.WorkshopId == scope.WorkshopId && d.Id == documentId && d.Kind == DocumentKind.Estimate)
            .Select(d => (Guid?)d.JobId)
            .SingleOrDefaultAsync(cancellationToken);
        var job = jobId is { } id ? await _access.LockJobAsync(scope, id, cancellationToken) : null;
        if (job is null)
        {
            return GarageErrors.Estimate.NotFound;
        }

        if (job.IsWorkLocked)
        {
            return GarageErrors.Job.Closed;
        }

        var target = await LoadAnswerTargetAsync(dbContext, scope.WorkshopId, documentId, cancellationToken);
        if (target.IsError)
        {
            return target.Errors;
        }

        var (document, lines) = target.Value;
        return lines.Any(l => !JobLine.HasReasons(l.ReasonNeeded, l.ImpactIfNotDone))
            ? GarageErrors.Estimate.ReasonsMissing
            : (job, document, lines);
    }

    /// <summary>
    /// A request for this version is answered by the staff-recorded answer. A request still open on an older version
    /// can no longer be answered, so it is cancelled: the customer's old link shows a neutral page and staff see it ended.
    /// </summary>
    private async Task SettleOpenRequestAsync(
        Job job,
        ApprovalRequest? request,
        Approval approval,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return;
        }

        if (request.DocumentId == approval.DocumentId)
        {
            request.Answer(approval.Decision, approval.At);
            return;
        }

        await CancelWaitingRequestsAsync(dbContext, job, memberId, approval.At, cancellationToken);
    }

    /// <summary>The estimate version being answered and the lines it asked about. Only the latest version can be answered.</summary>
    internal static async Task<ErrorOr<(DocumentVersion Document, List<EstimateLine> Lines)>> LoadAnswerTargetAsync(
        GarageDbContext dbContext,
        Guid workshopId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var document = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                d => d.WorkshopId == workshopId && d.Id == documentId && d.Kind == DocumentKind.Estimate,
                cancellationToken);
        if (document is null)
        {
            return GarageErrors.Estimate.NotFound;
        }

        var latest = await dbContext.DocumentVersions
            .AsNoTracking()
            .Where(d => d.WorkshopId == workshopId && d.JobId == document.JobId && d.Kind == DocumentKind.Estimate)
            .MaxAsync(d => d.Version, cancellationToken);
        if (latest != document.Version)
        {
            return GarageErrors.Estimate.NotLatest;
        }

        if (await dbContext.Approvals.AnyAsync(a => a.WorkshopId == workshopId && a.DocumentId == documentId, cancellationToken))
        {
            return GarageErrors.Approval.AlreadyAnswered;
        }

        var lines = await dbContext.EstimateLines
            .AsNoTracking()
            .Where(l => l.WorkshopId == workshopId && l.DocumentId == documentId && l.NeedsApproval)
            .OrderBy(l => l.SortOrder)
            .ToListAsync(cancellationToken);
        return lines.Count == 0 ? GarageErrors.Estimate.NothingToApprove : (document, lines);
    }

    /// <summary>One decision for every line the estimate asked about, at the quantity, price and wording the customer saw.</summary>
    internal static ErrorOr<List<ApprovalItemDecision>> MatchDecisions(
        IReadOnlyList<EstimateLine> asked,
        IReadOnlyList<ItemDecisionInput> items)
    {
        var byLine = items.GroupBy(i => i.JobLineId).ToDictionary(g => g.Key, g => g.Last());
        if (byLine.Count != asked.Count
            || asked.Any(l => !byLine.ContainsKey(l.JobLineId))
            || byLine.Values.Any(i => !Enum.IsDefined(i.Decision)))
        {
            return GarageErrors.Approval.DecisionIncomplete;
        }

        return asked
            .Select(l =>
            {
                var item = byLine[l.JobLineId];
                return new ApprovalItemDecision(l.JobLineId, item.Decision, l.Quantity, l.UnitPricePaise, l.WordingHash, item.Note);
            })
            .ToList();
    }

    internal static Task<ApprovalRequest?> OpenRequestForAsync(GarageDbContext dbContext, Job job, CancellationToken cancellationToken) =>
        dbContext.ApprovalRequests
            .AsTracking()
            .Where(r => r.WorkshopId == job.WorkshopId
                && r.JobId == job.Id
                && (r.Status == ApprovalRequestStatus.Sent || r.Status == ApprovalRequestStatus.Opened))
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Cancels every waiting request of the job, with a history entry for each: on delivery, when the job is cancelled
    /// and when staff record an answer on a newer version than the request asked about.
    /// </summary>
    internal static async Task CancelWaitingRequestsAsync(
        GarageDbContext dbContext,
        Job job,
        Guid? memberId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var open = await dbContext.ApprovalRequests
            .AsTracking()
            .Where(r => r.WorkshopId == job.WorkshopId
                && r.JobId == job.Id
                && (r.Status == ApprovalRequestStatus.Sent || r.Status == ApprovalRequestStatus.Opened))
            .ToListAsync(cancellationToken);
        foreach (var request in open.Where(r => r.End(ApprovalRequestStatus.Cancelled, now)))
        {
            dbContext.JobEvents.Add(JobEvent.Record(
                job,
                JobEventKind.ApprovalRequestCancelled,
                [new JobFieldChange("approvalRequest", request.RecipientEmailMasked, null)],
                memberId,
                now));
        }
    }

    /// <summary>
    /// Saves an answer and everything that follows from it in one transaction: the frozen approval, the job's approval
    /// state, each line's attention mark and a history entry. Two answers racing on one version meet on a unique
    /// index; the second gets "already answered".
    /// </summary>
    internal static async Task<ErrorOr<Success>> SaveAnswerAsync(
        GarageDbContext dbContext,
        Job job,
        Approval approval,
        List<ApprovalLine> lines,
        Guid? memberId,
        CancellationToken cancellationToken)
    {
        dbContext.Approvals.Add(approval);
        dbContext.ApprovalLines.AddRange(lines);
        var state = await WorkState.LoadAsync(dbContext, job.WorkshopId, job.Id, track: true, cancellationToken);
        state.Recompute(lines.ToDictionary(
            l => l.JobLineId,
            l => new LatestLineDecision(
                l.JobLineId,
                approval.Id,
                approval.DocumentId,
                l.Decision,
                l.Quantity,
                l.UnitPricePaise,
                l.WordingHash,
                l.CustomerNote,
                approval.CustomerComment,
                approval.Method,
                approval.At)));
        state.ApplyTo(job);
        var change = job.RecordExternalChange(
            JobEventKind.ApprovalRecorded,
            [
                new JobFieldChange("approval", null, approval.Decision.ToString()),
                new JobFieldChange("method", null, approval.Method.ToString()),
            ],
            memberId,
            approval.At);
        if (change.IsError)
        {
            return change.Errors;
        }

        if (change.Value.Event is { } jobEvent)
        {
            dbContext.JobEvents.Add(jobEvent);
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceFailures.IsUniqueViolation(ex))
        {
            return GarageErrors.Approval.AlreadyAnswered;
        }

        return Result.Success;
    }
}
