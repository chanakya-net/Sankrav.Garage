using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Money;
using Sankrav.Garage.Domain.Work;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Builds the Work tab for one job. Prices are left out for mechanics when the owner hides them. The approval link and
/// the customer's identity details are never part of it.
/// </summary>
internal sealed class WorkDtoBuilder(GarageDbContext dbContext, ApprovalMessageLookup whatsApp)
{
    private const int MinPhoneDigits = 6;

    public async Task<bool> CanSeePricesAsync(WorkshopScope scope, CancellationToken cancellationToken)
    {
        if (scope.Role != WorkshopRole.Mechanic)
        {
            return true;
        }

        var hidden = await dbContext.WorkshopDocumentSettings
            .AsNoTracking()
            .Where(s => s.WorkshopId == scope.WorkshopId)
            .Select(s => (bool?)s.HidePricesFromMechanics)
            .SingleOrDefaultAsync(cancellationToken);
        return hidden != true;
    }

    public async Task<JobWorkDto> BuildAsync(
        WorkshopScope scope,
        Job job,
        WorkState state,
        CancellationToken cancellationToken)
    {
        var seesPrices = await CanSeePricesAsync(scope, cancellationToken);
        var names = await LoadMemberNamesAsync(scope.WorkshopId, cancellationToken);
        var workshop = await dbContext.Workshops.AsNoTracking().SingleAsync(w => w.Id == scope.WorkshopId, cancellationToken);
        var customer = await dbContext.Customers
            .AsNoTracking()
            .SingleAsync(c => c.WorkshopId == scope.WorkshopId && c.Id == job.CustomerId, cancellationToken);
        var versions = await dbContext.DocumentVersions
            .AsNoTracking()
            .Where(d => d.WorkshopId == scope.WorkshopId && d.JobId == job.Id && d.Kind != DocumentKind.Intake)
            .OrderBy(d => d.Version)
            .ToListAsync(cancellationToken);
        var estimateVersions = versions.Where(v => v.Kind == DocumentKind.Estimate).ToDictionary(v => v.Id, v => v.Version);

        var lines = state.AllLines
            .Where(l => l.RemovedAt is null)
            .Select(l => ToLineDto(l, state, names, estimateVersions, seesPrices))
            .ToArray();
        var approvals = await BuildApprovalsAsync(
            scope.WorkshopId,
            job.Id,
            state,
            new ViewContext(names, estimateVersions, seesPrices),
            cancellationToken);
        var estimates = await BuildEstimatesAsync(scope.WorkshopId, versions, approvals, names, seesPrices, cancellationToken);
        var hasEmail = !string.IsNullOrWhiteSpace(customer.Email);
        var getsWhatsApp = await whatsApp.CanReachAsync(job, customer, cancellationToken);
        var phoneUsable = customer.PhoneNormalized.Count(char.IsAsciiDigit) >= MinPhoneDigits;
        var resend = new ResendContext(
            estimateVersions,
            names,
            seesPrices && (hasEmail || getsWhatsApp) && phoneUsable,
            versions.Where(v => v.Kind == DocumentKind.Estimate).MaxBy(v => v.Version)?.Id,
            approvals.Select(a => a.DocumentId).ToHashSet());
        var requests = await BuildRequestsAsync(scope, job, resend, cancellationToken);

        return new JobWorkDto(
            job.Id,
            job.JobNumber,
            job.Revision,
            job.WorkStatus,
            job.ApprovalState,
            workshop.TimeZone,
            Permissions(scope, job, seesPrices),
            hasEmail,
            getsWhatsApp,
            phoneUsable,
            seesPrices ? PlannedTotal(state) : null,
            seesPrices ? state.ApprovedTotalPaise : null,
            seesPrices ? ActualTotal(state) : null,
            lines,
            estimates,
            requests.FirstOrDefault(r => r.Status is ApprovalRequestStatus.Sent or ApprovalRequestStatus.Opened),
            requests,
            approvals,
            BuildHandover(job, versions, seesPrices));
    }

    public async Task<Dictionary<Guid, string>> LoadMemberNamesAsync(Guid workshopId, CancellationToken cancellationToken) =>
        await (
            from m in dbContext.WorkshopMembers.AsNoTracking()
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where m.WorkshopId == workshopId
            select new { m.Id, u.DisplayName })
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);

    internal static WorkPermissionsDto Permissions(WorkshopScope scope, Job job, bool seesPrices)
    {
        var open = !job.IsWorkLocked;
        var adviser = RolePermissions.HasPermission(scope.Role, GarageAction.JobCreateShareDeliver);
        return new WorkPermissionsDto(
            CanEditLines: open,
            CanSeePrices: seesPrices,
            CanSetPrices: open && seesPrices,
            // A mechanic who cannot see prices leaves sending to an adviser (the send endpoint refuses it too).
            CanSendForApproval: open && seesPrices,
            CanRecordApproval: open && adviser,
            CanCompleteAndDeliver: adviser && (open || (job.IsWorkComplete && job.CompletedAt.HasValue)),
            CanEditCustomer: adviser && !job.IsWorkComplete);
    }

    private static JobLineDto ToLineDto(
        JobLine line,
        WorkState state,
        Dictionary<Guid, string> names,
        Dictionary<Guid, int> estimateVersions,
        bool seesPrices)
    {
        var coverage = state.Coverage[line.Id];
        var price = seesPrices ? line.UnitPricePaise : null;
        LineDecisionDto? decision = null;
        if (state.Decisions.TryGetValue(line.Id, out var latest))
        {
            decision = new LineDecisionDto(
                latest.Decision,
                MoneyMath.FormatQuantity(latest.Quantity),
                seesPrices ? latest.UnitPricePaise : null,
                latest.CustomerNote,
                latest.CustomerComment,
                latest.Method,
                estimateVersions.TryGetValue(latest.DocumentId, out var v) ? v : null,
                latest.At);
        }

        var entries = state.Entries
            .Where(e => e.JobLineId == line.Id)
            .Select(e => ToEntryDto(e, names))
            .ToArray();
        return new JobLineDto(
            line.Id,
            line.Kind,
            line.Description,
            line.ReasonNeeded,
            line.ImpactIfNotDone,
            line.Unit,
            MoneyMath.FormatQuantity(line.PlannedQuantity),
            price,
            price is { } p ? MoneyMath.LineTotal(line.PlannedQuantity, p) : null,
            line.UnitPricePaise.HasValue,
            MoneyMath.FormatQuantity(state.UsedOf(line.Id)),
            coverage.Status,
            coverage.Need,
            line.Attention,
            decision,
            line.ProposedBy,
            names.GetValueOrDefault(line.ProposedBy, string.Empty),
            line.FavouriteId,
            entries,
            line.UpdatedAt);
    }

    internal static WorkEntryDto ToEntryDto(WorkEntry entry, Dictionary<Guid, string> names) =>
        new(
            entry.Id,
            entry.JobLineId,
            MoneyMath.FormatQuantity(entry.Quantity),
            entry.Kind,
            entry.Reason,
            entry.OnDeclinedLine,
            entry.MemberId,
            names.GetValueOrDefault(entry.MemberId, string.Empty),
            entry.CreatedAt);

    private static long PlannedTotal(WorkState state) =>
        state.LiveLines
            .Where(l => l.UnitPricePaise.HasValue && state.Coverage[l.Id].Status != LineApprovalStatus.Declined)
            .Sum(l => MoneyMath.LineTotal(l.PlannedQuantity, l.UnitPricePaise!.Value));

    private static long ActualTotal(WorkState state) =>
        state.LiveLines
            .Where(l => l.UnitPricePaise.HasValue && state.UsedOf(l.Id) > 0)
            .Sum(l => MoneyMath.LineTotal(state.UsedOf(l.Id), l.UnitPricePaise!.Value));

    private async Task<List<ApprovalDto>> BuildApprovalsAsync(
        Guid workshopId,
        Guid jobId,
        WorkState state,
        ViewContext view,
        CancellationToken cancellationToken)
    {
        var (names, estimateVersions, seesPrices) = view;
        var approvals = await dbContext.Approvals
            .AsNoTracking()
            .Where(a => a.WorkshopId == workshopId && a.JobId == jobId)
            .OrderByDescending(a => a.At)
            .ToListAsync(cancellationToken);
        if (approvals.Count == 0)
        {
            return [];
        }

        var ids = approvals.Select(a => a.Id).ToArray();
        var lines = await dbContext.ApprovalLines
            .AsNoTracking()
            .Where(l => l.WorkshopId == workshopId && ids.Contains(l.ApprovalId))
            .ToListAsync(cancellationToken);
        var descriptions = state.AllLines.ToDictionary(l => l.Id, l => l.Description);
        return approvals.Select(a => new ApprovalDto(
            a.Id,
            a.DocumentId,
            estimateVersions.GetValueOrDefault(a.DocumentId),
            a.Decision,
            a.Method,
            a.ApprovedByName,
            a.CustomerComment,
            a.EvidenceNote,
            a.RecipientEmail is null ? null : ContactNormalization.MaskEmail(a.RecipientEmail),
            a.Concern,
            a.RecordedBy is { } by ? names.GetValueOrDefault(by) : null,
            a.At,
            lines.Where(l => l.ApprovalId == a.Id)
                .Select(l => new ApprovalLineDto(
                    l.JobLineId,
                    descriptions.GetValueOrDefault(l.JobLineId, string.Empty),
                    l.Decision,
                    MoneyMath.FormatQuantity(l.Quantity),
                    seesPrices ? l.UnitPricePaise : null,
                    l.CustomerNote))
                .ToArray())).ToList();
    }

    private async Task<EstimateSummaryDto[]> BuildEstimatesAsync(
        Guid workshopId,
        List<DocumentVersion> versions,
        List<ApprovalDto> approvals,
        Dictionary<Guid, string> names,
        bool seesPrices,
        CancellationToken cancellationToken)
    {
        var estimates = versions.Where(v => v.Kind == DocumentKind.Estimate).ToList();
        if (estimates.Count == 0)
        {
            return [];
        }

        var ids = estimates.Select(e => e.Id).ToArray();
        var lines = await dbContext.EstimateLines
            .AsNoTracking()
            .Where(l => l.WorkshopId == workshopId && ids.Contains(l.DocumentId))
            .ToListAsync(cancellationToken);
        return estimates
            .OrderByDescending(e => e.Version)
            .Select(e =>
            {
                var own = lines.Where(l => l.DocumentId == e.Id).ToList();
                var payable = own.Where(l => l.Status != LineApprovalStatus.Declined).Sum(l => l.TotalPaise);
                var needs = own.Where(l => l.NeedsApproval).ToList();
                return new EstimateSummaryDto(
                    e.Id,
                    e.Version,
                    seesPrices ? payable : null,
                    seesPrices ? needs.Sum(l => l.TotalPaise) : null,
                    needs.Count,
                    approvals.FirstOrDefault(a => a.DocumentId == e.Id)?.Decision,
                    e.CreatedAt,
                    names.GetValueOrDefault(e.CreatedBy, string.Empty),
                    needs.OrderBy(l => l.SortOrder).Select(l => l.JobLineId).ToArray());
            })
            .ToArray();
    }

    private async Task<List<ApprovalRequestDto>> BuildRequestsAsync(
        WorkshopScope scope,
        Job job,
        ResendContext resend,
        CancellationToken cancellationToken)
    {
        var (estimateVersions, names, canSendAtAll, latestEstimateId, answeredDocuments) = resend;
        var requests = await dbContext.ApprovalRequests
            .AsNoTracking()
            .Where(r => r.WorkshopId == scope.WorkshopId && r.JobId == job.Id)

            // The same order ApprovalSendStore.ResendAsync uses to pick the newest request.
            .NewestFirst()
            .ToListAsync(cancellationToken);
        var latestId = requests.FirstOrDefault()?.Id;
        return requests.Select(r => new ApprovalRequestDto(
            r.Id,
            r.DocumentId,
            estimateVersions.GetValueOrDefault(r.DocumentId),
            r.Status,
            r.RecipientEmailMasked,
            r.EmailStatus,
            r.SentAt,
            r.ExpiresAt,
            r.FirstOpenedAt,
            r.FailedIdentityChecks,
            r.SentBy,
            names.GetValueOrDefault(r.SentBy, string.Empty),
            r.SenderChangedContact,
            // The same checks the resend endpoint makes: the newest request, still resendable, for the newest estimate
            // version, not answered yet, by someone who may send (prices visible) to a customer who can get it.
            CanResend: canSendAtAll
                && !job.IsWorkLocked
                && r.Id == latestId
                && r.CanResend
                && r.DocumentId == latestEstimateId
                && !answeredDocuments.Contains(r.DocumentId),
            // Same rule as the cancel endpoint: a mechanic can cancel only a request they sent.
            CanCancel: !job.IsWorkLocked && r.IsWaiting && (scope.Role != WorkshopRole.Mechanic || r.SentBy == scope.MemberId)))
            .ToList();
    }

    /// <summary>What decides whether a request can be resent, beyond the request itself.</summary>
    private sealed record ResendContext(
        Dictionary<Guid, int> EstimateVersions,
        Dictionary<Guid, string> Names,
        bool CanSendAtAll,
        Guid? LatestEstimateId,
        HashSet<Guid> AnsweredDocuments);

    private sealed record ViewContext(Dictionary<Guid, string> Names, Dictionary<Guid, int> EstimateVersions, bool SeesPrices);

    private static HandoverDto BuildHandover(Job job, List<DocumentVersion> versions, bool seesPrices)
    {
        var completion = versions.Where(v => v.Kind == DocumentKind.Completion).MaxBy(v => v.Version);
        long? total = null;
        if (completion is not null && seesPrices)
        {
            total = JsonSerializer.Deserialize<CompletionContentV1>(completion.ContentJson, DocumentVersionStore.ContentJsonOptions)
                ?.TotalPaise;
        }

        return new HandoverDto(
            job.CompletedAt,
            job.DeliveredAt,
            job.ExternalBillNumber,
            job.DifferenceReason,
            completion?.Id,
            completion?.Version,
            total);
    }
}
