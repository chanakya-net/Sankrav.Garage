using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Staff side of online approval: send, resend and cancel a request. The link's token is made by the caller and only
/// its hash reaches the database. Sending a newer version replaces the open request for the job. Every write locks the
/// job row first and the request row second, the same order as the customer's answer, so the two never deadlock.
/// </summary>
internal sealed class ApprovalSendStore(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
{
    private readonly WorkJobAccess _access = new(dbContext);

    public async Task<ErrorOr<SentApprovalRecord>> SendAsync(SendApprovalInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var locked = await LockSendTargetAsync(scope, input.DocumentId, cancellationToken);
        if (locked.IsError)
        {
            return locked.Errors;
        }

        var (job, document) = locked.Value;
        var customer = await LoadCustomerAsync(job, cancellationToken);
        var contact = CheckContact(customer);
        if (contact.IsError)
        {
            return contact.Errors;
        }

        await ReplaceOpenRequestAsync(job, scope.MemberId, input.Now, cancellationToken);
        var request = await CreateRequestAsync(input, job, customer, document, cancellationToken);
        dbContext.ApprovalRequests.Add(request);
        RecordRequestEvent(job, JobEventKind.ApprovalRequestSent, request, scope.MemberId, input.Now);
        await AlertManagersIfMechanicAsync(scope, job, request, document.Version, input.Now, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        var record = await BuildRecordAsync(scope, job, request, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return record;
    }

    /// <summary>
    /// A new link for the same request, sent to the customer's current email. Every viewing session of the old link
    /// ends, so a browser that passed the identity check before the resend has to pass it again.
    /// </summary>
    public async Task<ErrorOr<SentApprovalRecord>> ResendAsync(ResendApprovalInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var loaded = await LoadRequestForChangeAsync(scope, input.RequestId, cancellationToken);
        if (loaded.IsError)
        {
            return loaded.Errors;
        }

        var (job, request) = loaded.Value;
        var latestId = await LatestRequestIdAsync(scope.WorkshopId, job.Id, cancellationToken);
        var answered = await dbContext.Approvals
            .AnyAsync(a => a.WorkshopId == scope.WorkshopId && a.DocumentId == request.DocumentId, cancellationToken);
        if (!request.CanResend || latestId != request.Id || answered)
        {
            return GarageErrors.Approval.RequestNotOpen;
        }

        // A newer estimate version has been made since: the customer would answer work that is out of date, and the
        // answer would be refused anyway. Staff send the newer version instead.
        if (!await IsLatestEstimateAsync(dbContext, scope.WorkshopId, job.Id, request.DocumentId, cancellationToken))
        {
            return GarageErrors.Estimate.NotLatest;
        }

        var customer = await LoadCustomerAsync(job, cancellationToken);
        var contact = CheckContact(customer);
        if (contact.IsError)
        {
            return contact.Errors;
        }

        var changedContact = await ChangedContactAsync(customer, request.SentBy, cancellationToken)
            || (scope.MemberId != request.SentBy && await ChangedContactAsync(customer, scope.MemberId, cancellationToken));
        var identity = input.HashIdentity(request.Id, ApprovalIdentityText.NormalizeJobNumber(job.JobNumber), Digits(customer));
        request.Resend(
            new ApprovalResendInput(
                input.TokenHash,
                identity,
                customer.Email!,
                await LinkDaysAsync(scope.WorkshopId, cancellationToken),
                changedContact),
            input.Now);
        await dbContext.ApprovalViewSessions
            .Where(s => s.WorkshopId == scope.WorkshopId && s.RequestId == request.Id)
            .ExecuteDeleteAsync(cancellationToken);
        RecordRequestEvent(job, JobEventKind.ApprovalRequestResent, request, scope.MemberId, input.Now);
        var version = await dbContext.DocumentVersions
            .Where(d => d.WorkshopId == scope.WorkshopId && d.Id == request.DocumentId)
            .Select(d => d.Version)
            .SingleAsync(cancellationToken);
        await AlertManagersIfMechanicAsync(scope, job, request, version, input.Now, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        var record = await BuildRecordAsync(scope, job, request, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return record;
    }

    /// <summary>Locks the job and checks the caller may see it before reading anything else about the estimate.</summary>
    private async Task<ErrorOr<(Job Job, DocumentVersion Document)>> LockSendTargetAsync(
        WorkshopScope scope,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var jobId = await dbContext.DocumentVersions
            .Where(d => d.WorkshopId == scope.WorkshopId && d.Id == documentId && d.Kind == DocumentKind.Estimate)
            .Select(d => (Guid?)d.JobId)
            .SingleOrDefaultAsync(cancellationToken);
        if (jobId is null)
        {
            return GarageErrors.Estimate.NotFound;
        }

        // A job the caller cannot see reads the same as an estimate that does not exist, as when recording an answer.
        var job = await _access.LockJobAsync(scope, jobId.Value, cancellationToken);
        if (job is null)
        {
            return GarageErrors.Estimate.NotFound;
        }

        if (job.IsWorkLocked)
        {
            return GarageErrors.Job.Closed;
        }

        var target = await WorkApprovalStore.LoadAnswerTargetAsync(dbContext, scope.WorkshopId, documentId, cancellationToken);
        if (target.IsError)
        {
            return target.Errors;
        }

        var (document, asked) = target.Value;
        return asked.Any(l => string.IsNullOrWhiteSpace(l.ReasonNeeded) || string.IsNullOrWhiteSpace(l.ImpactIfNotDone))
            ? GarageErrors.Estimate.ReasonsMissing
            : (job, document);
    }

    public async Task<ErrorOr<JobWorkDto>> CancelAsync(
        WorkshopScope scope,
        Guid requestId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var loaded = await LoadRequestForChangeAsync(scope, requestId, cancellationToken);
        if (loaded.IsError)
        {
            return loaded.Errors;
        }

        var (job, request) = loaded.Value;
        if (scope.Role == WorkshopRole.Mechanic && request.SentBy != scope.MemberId)
        {
            return GarageErrors.Approval.CancelForbidden;
        }

        if (!request.IsWaiting || !request.End(ApprovalRequestStatus.Cancelled, now))
        {
            return GarageErrors.Approval.RequestNotOpen;
        }

        RecordRequestEvent(job, JobEventKind.ApprovalRequestCancelled, request, scope.MemberId, now);
        await dbContext.SaveChangesAsync(cancellationToken);
        var dto = await _access.BuildWorkAsync(scope, job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    /// <summary>
    /// Records whether the email went out. A result for an older link (the request was resent since) is ignored.
    /// A failure tells the sender in the app.
    /// </summary>
    public async Task RecordEmailResultAsync(
        Guid workshopId,
        Guid requestId,
        string expectedTokenHash,
        bool succeeded,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var jobId = await dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == workshopId && r.Id == requestId)
            .Select(r => (Guid?)r.JobId)
            .SingleOrDefaultAsync(cancellationToken);
        var job = jobId is { } id
            ? await dbContext.Jobs
                .Where(j => j.WorkshopId == workshopId && j.Id == id)
                .ForNoKeyUpdate()
                .LockSingleOrDefaultAsync(dbContext, cancellationToken)
            : null;
        var request = job is null ? null : await LockRequestAsync(workshopId, requestId, cancellationToken);
        if (job is null || request is null || request.TokenHash != expectedTokenHash)
        {
            await tx.CommitAsync(cancellationToken);
            return;
        }

        if (request.RecordEmailResult(succeeded))
        {
            RecordEmailFailed(dbContext, request, now);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    /// <summary>True when the document is the job's newest estimate version, the only one a customer can answer.</summary>
    internal static async Task<bool> IsLatestEstimateAsync(
        GarageDbContext dbContext,
        Guid workshopId,
        Guid jobId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var latestId = await dbContext.DocumentVersions
            .AsNoTracking()
            .Where(d => d.WorkshopId == workshopId && d.JobId == jobId && d.Kind == DocumentKind.Estimate)
            .OrderByDescending(d => d.Version)
            .Select(d => (Guid?)d.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return latestId == documentId;
    }

    /// <summary>The history entry and the sender's alert for an approval email that did not go out.</summary>
    internal static void RecordEmailFailed(GarageDbContext dbContext, ApprovalRequest request, DateTimeOffset now)
    {
        dbContext.JobEvents.Add(JobEvent.RecordForJob(
            request.WorkshopId,
            request.JobId,
            JobEventKind.ApprovalEmailFailed,
            [new JobFieldChange("approvalRequest", null, request.RecipientEmailMasked)],
            null,
            now));
        dbContext.StaffAlerts.Add(StaffAlert.Create(
            request.WorkshopId,
            request.JobId,
            request.SentBy,
            StaffAlertKind.ApprovalEmailFailed,
            new StaffAlertDetails(RequestId: request.Id),
            now));
    }

    private async Task<ErrorOr<(Job Job, ApprovalRequest Request)>> LoadRequestForChangeAsync(
        WorkshopScope scope,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var jobId = await dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == scope.WorkshopId && r.Id == requestId)
            .Select(r => (Guid?)r.JobId)
            .SingleOrDefaultAsync(cancellationToken);
        var job = jobId is { } id ? await _access.LockJobAsync(scope, id, cancellationToken) : null;
        if (job is null)
        {
            return GarageErrors.Approval.RequestNotFound;
        }

        if (job.IsWorkLocked)
        {
            return GarageErrors.Job.Closed;
        }

        var request = await LockRequestAsync(scope.WorkshopId, requestId, cancellationToken);
        return request is null ? GarageErrors.Approval.RequestNotFound : (job, request);
    }

    /// <summary>Locks the request row. Always called after the job row is locked.</summary>
    private Task<ApprovalRequest?> LockRequestAsync(Guid workshopId, Guid requestId, CancellationToken cancellationToken) =>
        dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == workshopId && r.Id == requestId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

    private Task<Customer> LoadCustomerAsync(Job job, CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .SingleAsync(c => c.WorkshopId == job.WorkshopId && c.Id == job.CustomerId, cancellationToken);

    private static ErrorOr<Success> CheckContact(Customer customer)
    {
        if (string.IsNullOrWhiteSpace(customer.Email))
        {
            return GarageErrors.Approval.CustomerEmailRequired;
        }

        return Digits(customer).Length < ApprovalIdentityText.PhoneDigitsChecked
            ? GarageErrors.Approval.CustomerPhoneTooShort
            : Result.Success;
    }

    private static string Digits(Customer customer) => ApprovalIdentityText.LastPhoneDigits(customer.PhoneNormalized);

    /// <summary>
    /// True when the email or phone the request uses was last set by this member. Only email and phone count (the
    /// link goes to one, the identity check uses the other); a name fix does not. There is no time limit: whoever
    /// set the current value is what matters, however long ago.
    /// </summary>
    private async Task<bool> ChangedContactAsync(Customer customer, Guid memberId, CancellationToken cancellationToken)
    {
        foreach (var field in new[] { CustomerChange.EmailField, CustomerChange.PhoneField })
        {
            var lastBy = await dbContext.CustomerChanges
                .AsNoTracking()
                .Where(c => c.WorkshopId == customer.WorkshopId && c.CustomerId == customer.Id && c.Field == field)
                .OrderByDescending(c => c.At)
                .Select(c => (Guid?)c.MemberId)
                .FirstOrDefaultAsync(cancellationToken);
            if (lastBy == memberId)
            {
                return true;
            }
        }

        return false;
    }

    private async Task ReplaceOpenRequestAsync(Job job, Guid memberId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = await WorkApprovalStore.OpenRequestForAsync(dbContext, job, cancellationToken);
        if (open is not null && open.End(ApprovalRequestStatus.Replaced, now))
        {
            RecordRequestEvent(job, JobEventKind.ApprovalRequestReplaced, open, memberId, now);

            // Saved before the insert so the one-open-request-per-job index never sees two.
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<ApprovalRequest> CreateRequestAsync(
        SendApprovalInput input,
        Job job,
        Customer customer,
        DocumentVersion document,
        CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        // Time-ordered, so IDs follow the send order across clock ticks (ApprovalRequestOrder does not rely on it).
        var requestId = Guid.CreateVersion7(input.Now);
        var payable = await dbContext.EstimateLines
            .Where(l => l.WorkshopId == scope.WorkshopId && l.DocumentId == document.Id && l.Status != LineApprovalStatus.Declined)
            .SumAsync(l => l.TotalPaise, cancellationToken);
        var changedContact = await ChangedContactAsync(customer, scope.MemberId, cancellationToken);
        return ApprovalRequest.Create(
            new ApprovalRequestCreateInput(
                requestId,
                scope.WorkshopId,
                job.Id,
                document.Id,
                input.TokenHash,
                customer.Email!,
                input.HashIdentity(requestId, ApprovalIdentityText.NormalizeJobNumber(job.JobNumber), Digits(customer)),
                scope.MemberId,
                await LinkDaysAsync(scope.WorkshopId, cancellationToken),
                document.Language,
                payable,
                changedContact),
            input.Now);
    }

    /// <summary>The newest request on the job, in the order the Work tab lists them (ApprovalRequestOrder).</summary>
    private Task<Guid> LatestRequestIdAsync(Guid workshopId, Guid jobId, CancellationToken cancellationToken) =>
        dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == workshopId && r.JobId == jobId)
            .NewestFirst()
            .Select(r => r.Id)
            .FirstAsync(cancellationToken);

    private async Task<int> LinkDaysAsync(Guid workshopId, CancellationToken cancellationToken) =>
        await dbContext.WorkshopDocumentSettings
            .Where(s => s.WorkshopId == workshopId)
            .Select(s => (int?)s.ApprovalLinkDays)
            .SingleOrDefaultAsync(cancellationToken) ?? ApprovalRequest.DefaultLinkDays;

    /// <summary>A request sent or resent by a mechanic tells the advisers, managers and owner, so they can step in.</summary>
    private async Task AlertManagersIfMechanicAsync(
        WorkshopScope scope,
        Job job,
        ApprovalRequest request,
        int estimateVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (scope.Role != WorkshopRole.Mechanic)
        {
            return;
        }

        var recipients = await ApprovalAlerts.AdvisersAndUpAsync(dbContext, scope.WorkshopId, cancellationToken);
        dbContext.StaffAlerts.AddRange(recipients.Select(memberId => StaffAlert.Create(
            scope.WorkshopId,
            job.Id,
            memberId,
            StaffAlertKind.ApprovalSentByMechanic,
            new StaffAlertDetails(EstimateVersion: estimateVersion, RequestId: request.Id),
            now)));
    }

    private void RecordRequestEvent(Job job, JobEventKind kind, ApprovalRequest request, Guid? memberId, DateTimeOffset now) =>
        dbContext.JobEvents.Add(JobEvent.Record(
            job,
            kind,
            [new JobFieldChange("approvalRequest", null, request.RecipientEmailMasked)],
            memberId,
            now));

    private async Task<SentApprovalRecord> BuildRecordAsync(
        WorkshopScope scope,
        Job job,
        ApprovalRequest request,
        CancellationToken cancellationToken)
    {
        var work = await _access.BuildWorkAsync(scope, job, cancellationToken);
        var workshop = await dbContext.Workshops.AsNoTracking().SingleAsync(w => w.Id == scope.WorkshopId, cancellationToken);
        var registration = await dbContext.Vehicles
            .Where(v => v.WorkshopId == scope.WorkshopId && v.Id == job.VehicleId)
            .Select(v => v.RegistrationNumber)
            .SingleAsync(cancellationToken);
        var dto = work.Requests.Single(r => r.Id == request.Id);
        var email = new ApprovalEmailContext(
            scope.WorkshopId,
            request.Id,
            request.TokenHash!,
            request.RecipientEmail,
            workshop.Name,
            registration,
            request.EstimatedTotalPaise,
            request.ExpiresAt,
            workshop.TimeZone,
            request.Language);
        return new SentApprovalRecord(dto, work, email);
    }
}
