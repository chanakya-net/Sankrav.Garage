using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Application.Features.Approvals;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>What the worker that delivers an approval link asks and records while the link is on its way.</summary>
internal sealed class ApprovalLinkStore(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    IApprovalIdentityPrimitives identity)
{
    public async Task<bool> FallBackToEmailAsync(
        Guid workshopId,
        Guid requestId,
        string expectedTokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        // Only this row changes, so the job needs no lock.
        var request = await dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == workshopId && r.Id == requestId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        var changed = request is not null && await CanUseLinkAsync(request, cancellationToken)
            && await ApprovalSendStore.IsLatestEstimateAsync(
                dbContext, workshopId, request.JobId, request.DocumentId, cancellationToken)
            && string.Equals(
                (await CustomerOfAsync(workshopId, request.JobId, cancellationToken)).Email,
                request.RecipientEmail,
                StringComparison.OrdinalIgnoreCase)
            && request.FallBackToEmail(expectedTokenHash, now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return changed;
    }

    public async Task<ApprovalLinkState> CheckLinkAsync(
        ApprovalLinkCheck link,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        var (request, customer, isUsable) = await ReadAsync(link.WorkshopId, link.RequestId, cancellationToken);
        if (request is null || request.TokenHash != link.TokenHash || !request.IsOpen(now) || !request.IsSentByMessage)
        {
            return ApprovalLinkState.Superseded;
        }

        return isUsable && customer is { MessagesAllowed: true, MessagesAnswerId: { } answerId }
            && answerId.ToString("N") == link.ConsentReference
            && ContactNormalization.IndianMobile(customer.Phone) == link.PhoneNumber
            ? ApprovalLinkState.Current
            : ApprovalLinkState.ContactChanged;
    }

    public async Task<ApprovalLinkState> CheckEmailLinkAsync(
        Guid workshopId,
        Guid requestId,
        string expectedTokenHash,
        string address,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var (request, customer, isUsable) = await ReadAsync(workshopId, requestId, cancellationToken);
        if (request is null || request.TokenHash != expectedTokenHash || !request.IsOpen(now) || request.IsSentByMessage)
        {
            return ApprovalLinkState.Superseded;
        }

        return isUsable && string.Equals(customer?.Email, address, StringComparison.OrdinalIgnoreCase)
            ? ApprovalLinkState.Current
            : ApprovalLinkState.ContactChanged;
    }

    private async Task<(ApprovalRequest? Request, Customer? Customer, bool IsUsable)> ReadAsync(
        Guid workshopId,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var request = await dbContext.ApprovalRequests.AsNoTracking()
            .SingleOrDefaultAsync(r => r.WorkshopId == workshopId && r.Id == requestId, cancellationToken);
        if (request is not null && !await ApprovalSendStore.IsLatestEstimateAsync(
                dbContext, workshopId, request.JobId, request.DocumentId, cancellationToken))
        {
            // The page would tell the customer that the estimate was replaced.
            request = null;
        }

        var customer = request is null ? null : await CustomerOfAsync(workshopId, request.JobId, cancellationToken);
        var isUsable = request is not null && await CanUseLinkAsync(request, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return (request, customer, isUsable);
    }

    /// <summary>
    /// The page is closed while the work is complete, and it asks for digits of the phone number as it was when the link
    /// was made. A link that opens nothing is reported to staff instead, who send it again.
    /// </summary>
    private async Task<bool> CanUseLinkAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        var job = await dbContext.Jobs.AsNoTracking()
            .SingleAsync(j => j.WorkshopId == request.WorkshopId && j.Id == request.JobId, cancellationToken);
        var customer = await CustomerOfAsync(request.WorkshopId, request.JobId, cancellationToken);
        return !job.IsWorkLocked && identity.VerifyIdentity(
            request.Id,
            request.IdentityCheckHash,
            ApprovalIdentityText.NormalizeJobNumber(job.JobNumber),
            ApprovalIdentityText.LastPhoneDigits(customer.PhoneNormalized));
    }

    private Task<Customer> CustomerOfAsync(Guid workshopId, Guid jobId, CancellationToken cancellationToken) =>
        dbContext.Jobs.AsNoTracking()
            .Where(j => j.WorkshopId == workshopId && j.Id == jobId)
            .Join(dbContext.Customers.AsNoTracking().Where(c => c.WorkshopId == workshopId), j => j.CustomerId, c => c.Id, (_, c) => c)
            .SingleAsync(cancellationToken);
}
