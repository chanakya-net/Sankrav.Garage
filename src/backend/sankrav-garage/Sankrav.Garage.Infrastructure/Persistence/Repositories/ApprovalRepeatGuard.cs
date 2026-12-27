using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Whether a link may be sent, or is on its way already. Asked under the job lock.</summary>
internal sealed class ApprovalRepeatGuard(GarageDbContext dbContext)
{
    private static readonly TimeSpan RepeatedPress = TimeSpan.FromSeconds(30);
    private static readonly string[] ContactFields =
        [CustomerChange.PhoneField, CustomerChange.EmailField, CustomerChange.MessagesField];

    /// <summary>A link that failed to go out does not count: staff send a new one.</summary>
    public async Task<bool> HasOpenLinkAsync(Job job, Guid documentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = await WorkApprovalStore.OpenRequestForAsync(dbContext, job, cancellationToken);
        return open is not null && open.DocumentId == documentId && open.IsOpen(now)
            && open.EmailStatus != DocumentCodeEmailStatus.Failed;
    }

    /// <summary>
    /// A press repeated after a lost reply, or by two people: another link would end the one just sent. A corrected
    /// number or address needs a new link at once.
    /// </summary>
    public async Task<bool> WasJustResentAsync(Job job, ApprovalRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // The resend of an earlier request on the job says nothing about this one.
        var since = now - RepeatedPress > request.SentAt ? now - RepeatedPress : request.SentAt;
        var resentAt = await dbContext.JobEvents.AsNoTracking()
            .Where(e => e.WorkshopId == job.WorkshopId && e.JobId == job.Id
                && e.Kind == JobEventKind.ApprovalRequestResent && e.At > since)
            .MaxAsync(e => (DateTimeOffset?)e.At, cancellationToken);
        return resentAt is not null && request.IsOpen(now) && request.EmailStatus != DocumentCodeEmailStatus.Failed
            && !await dbContext.CustomerChanges.AnyAsync(
                c => c.WorkshopId == job.WorkshopId && c.CustomerId == job.CustomerId && c.At >= resentAt
                    && ContactFields.Contains(c.Field),
                cancellationToken);
    }

    public async Task<Error?> FindResendRefusalAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        var latestId = await LatestRequestIdAsync(request.WorkshopId, request.JobId, cancellationToken);
        var answered = await dbContext.Approvals
            .AnyAsync(a => a.WorkshopId == request.WorkshopId && a.DocumentId == request.DocumentId, cancellationToken);
        if (!request.CanResend || latestId != request.Id || answered)
        {
            return GarageErrors.Approval.RequestNotOpen;
        }

        // A newer estimate version has been made since: the customer would answer work that is out of date, and the
        // answer would be refused anyway. Staff send the newer version instead.
        return await ApprovalSendStore.IsLatestEstimateAsync(
                dbContext, request.WorkshopId, request.JobId, request.DocumentId, cancellationToken)
            ? null
            : GarageErrors.Estimate.NotLatest;
    }

    /// <summary>The newest request on the job, in the order the Work tab lists them (ApprovalRequestOrder).</summary>
    private Task<Guid> LatestRequestIdAsync(Guid workshopId, Guid jobId, CancellationToken cancellationToken) =>
        dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == workshopId && r.JobId == jobId)
            .NewestFirst()
            .Select(r => r.Id)
            .FirstAsync(cancellationToken);
}
