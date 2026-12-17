using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// What the customer's approval page shows. Everything comes from the frozen estimate version, so later edits by staff
/// never change what the customer is answering. Nothing here names a staff member or another customer.
/// </summary>
internal sealed class PublicApprovalViews(GarageDbContext dbContext)
{
    /// <summary>The neutral page: the same for an unknown, expired, cancelled or locked link. No workshop, default language.</summary>
    public static PublicApprovalState Neutral { get; } = new(PublicApprovalStage.Unavailable, DocumentLanguages.Default);

    public async Task<PublicApprovalState> StateAsync(
        ApprovalRequest request,
        bool hasSession,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var stage = StageOf(request, hasSession, now);

        // A newer estimate version has been made since this one was sent. It can no longer be answered (only the
        // latest version can), so after the identity check the page says "replaced", even before staff send the
        // newer version, rather than offering a form whose answer would be refused.
        if (stage == PublicApprovalStage.Ready
            && !await ApprovalSendStore.IsLatestEstimateAsync(
                dbContext,
                request.WorkshopId,
                request.JobId,
                request.DocumentId,
                cancellationToken))
        {
            stage = PublicApprovalStage.Replaced;
        }

        if (stage == PublicApprovalStage.Unavailable)
        {
            return Neutral;
        }

        var workshopName = await WorkshopNameAsync(request, cancellationToken);
        var view = stage is PublicApprovalStage.Ready or PublicApprovalStage.Answered
            ? await ViewAsync(request, cancellationToken)
            : null;
        return new PublicApprovalState(stage, request.Language, workshopName, view);
    }

    /// <summary>The page shown on the wrong try that locks the link. Later visits get the neutral page.</summary>
    public async Task<PublicApprovalState> LockedNowAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
        new(PublicApprovalStage.Locked, request.Language, await WorkshopNameAsync(request, cancellationToken));

    /// <summary>
    /// What a visitor may see. Before the identity check every link that has ended for the customer (unknown,
    /// expired, cancelled, locked) is the same neutral page, so the page never tells an outsider what happened.
    /// A waiting, answered or replaced link within its time asks for the identity check; only after it passes does
    /// the page say "answered" (with the answers) or "replaced".
    /// </summary>
    public static PublicApprovalStage StageOf(ApprovalRequest request, bool hasSession, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var replaced = request.Status == ApprovalRequestStatus.Replaced;
        if (request.LockedAt is not null
            || request.ExpiresAt <= now
            || !(request.IsWaiting || request.IsAnswered || replaced))
        {
            return PublicApprovalStage.Unavailable;
        }

        if (!hasSession)
        {
            return PublicApprovalStage.NeedsIdentity;
        }

        return request.IsAnswered ? PublicApprovalStage.Answered
            : replaced ? PublicApprovalStage.Replaced
            : PublicApprovalStage.Ready;
    }

    private Task<string> WorkshopNameAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
        dbContext.Workshops
            .Where(w => w.Id == request.WorkshopId)
            .Select(w => w.Name)
            .SingleAsync(cancellationToken);

    public Task<bool> HasSessionAsync(
        ApprovalRequest request,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        string.IsNullOrEmpty(sessionHash)
            ? Task.FromResult(false)
            : dbContext.ApprovalViewSessions
                .AsNoTracking()
                .AnyAsync(
                    s => s.WorkshopId == request.WorkshopId
                        && s.RequestId == request.Id
                        && s.SessionHash == sessionHash
                        && s.ExpiresAt > now,
                    cancellationToken);

    private async Task<PublicApprovalView> ViewAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        var document = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleAsync(d => d.WorkshopId == request.WorkshopId && d.Id == request.DocumentId, cancellationToken);
        var content = JsonSerializer.Deserialize<EstimateContentV1>(document.ContentJson, DocumentVersionStore.ContentJsonOptions)!;
        var lines = await dbContext.EstimateLines
            .AsNoTracking()
            .Where(l => l.WorkshopId == request.WorkshopId && l.DocumentId == document.Id)
            .OrderBy(l => l.SortOrder)
            .ToListAsync(cancellationToken);
        var approval = await dbContext.Approvals
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.WorkshopId == request.WorkshopId && a.DocumentId == document.Id, cancellationToken);
        var answers = approval is null
            ? []
            : await dbContext.ApprovalLines
                .AsNoTracking()
                .Where(l => l.WorkshopId == request.WorkshopId && l.ApprovalId == approval.Id)
                .ToDictionaryAsync(l => l.JobLineId, cancellationToken);

        return new PublicApprovalView(
            content.Workshop.Name,
            content.Workshop.Phone,
            content.JobNumber,
            content.VehicleRegistration,
            content.VehicleMakeModel,
            document.Version,
            document.CreatedAt,
            content.Workshop.TimeZone,
            lines.Where(l => l.NeedsApproval).Select(l => Item(l, answers.GetValueOrDefault(l.JobLineId))).ToArray(),
            lines.Where(l => !l.NeedsApproval && l.Status == LineApprovalStatus.Covered).Select(l => Item(l, null)).ToArray(),
            content.ApprovedBeforePaise,
            approval?.CustomerComment,
            approval?.At);
    }

    private static PublicApprovalItem Item(EstimateLine line, ApprovalLine? answer) =>
        new(
            line.JobLineId,
            line.Kind,
            line.Description,
            line.Unit,
            MoneyMath.FormatQuantity(line.Quantity),
            line.UnitPricePaise,
            line.TotalPaise,
            line.ReasonNeeded,
            line.ImpactIfNotDone,
            answer?.Decision,
            answer?.CustomerNote);
}
