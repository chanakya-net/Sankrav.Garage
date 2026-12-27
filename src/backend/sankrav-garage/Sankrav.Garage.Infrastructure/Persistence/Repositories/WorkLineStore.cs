using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lines and work entries. Every write locks the job row FOR NO KEY UPDATE first,
/// so the approval state stored on the job is worked out again from the same data the change saw.
/// Lines and approvals raise the revision; work entries, like notes, do not.
/// </summary>
internal sealed class WorkLineStore(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    ApprovalMessageLookup whatsApp)
{
    private readonly WorkJobAccess _access = new(dbContext, whatsApp);

    public async Task<ErrorOr<JobWorkDto>> GetWorkAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        var dto = await _access.BuildWorkAsync(scope, job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    public async Task<ErrorOr<JobWorkDto>> ChangeLineAsync(LineChangeInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var locked = await _access.LockEditableJobAsync(scope, input.JobId, input.ExpectedRevision, cancellationToken);
        if (locked.IsError)
        {
            return locked.Errors;
        }

        var job = locked.Value;
        var state = await WorkState.LoadAsync(dbContext, scope.WorkshopId, job.Id, track: true, cancellationToken);
        var seesPrices = await _access.Builder.CanSeePricesAsync(scope, cancellationToken);
        var applied = input.Operation switch
        {
            LineOperation.Add => await AddLineAsync(input, job, state, seesPrices, cancellationToken),
            LineOperation.Update => await UpdateLineAsync(input, state, seesPrices, cancellationToken),
            _ => RemoveLine(input, state),
        };
        if (applied.IsError)
        {
            return applied.Errors;
        }

        var (kind, changes) = applied.Value;
        if (changes.Count > 0)
        {
            // History keeps the full change, amounts included; JobQueries redacts prices when a mechanic who cannot
            // see them reads it, so turning the setting off later shows advisers the real history.
            var change = job.RecordLineChange(input.ExpectedRevision, kind, changes, scope.Actor, input.Now);
            if (change.IsError)
            {
                return change.Errors;
            }

            state.Recompute();
            state.ApplyTo(job);
            if (change.Value.Event is { } jobEvent)
            {
                dbContext.JobEvents.Add(jobEvent);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var dto = await _access.Builder.BuildAsync(scope, job, state, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    public async Task<ErrorOr<JobWorkDto>> RecordWorkEntryAsync(RecordWorkEntryInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        // The job row lock puts entries for one job in a line, so a retry racing the first attempt finds its entry.
        var job = await _access.LockJobAsync(scope, input.JobId, cancellationToken);
        if (job is null)
        {
            return GarageErrors.Job.NotFound;
        }

        var repeat = await RepeatedEntryAsync(input, job, cancellationToken);
        if (repeat is not null)
        {
            return repeat.Value;
        }

        if (job.IsWorkLocked)
        {
            return GarageErrors.Job.Closed;
        }

        var state = await WorkState.LoadAsync(dbContext, scope.WorkshopId, job.Id, track: true, cancellationToken);
        var created = CreateEntry(input, scope.MemberId, state);
        if (created.IsError)
        {
            return created.Errors;
        }

        var entry = created.Value;
        var line = state.AllLines.Single(l => l.Id == entry.JobLineId);
        dbContext.WorkEntries.Add(entry);
        state.AddEntry(entry);
        state.ApplyTo(job);
        dbContext.JobEvents.Add(EntryEvent(job, entry, line.Description));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceFailures.IsUniqueViolation(ex))
        {
            // The same ID saved at the same moment for another job of this workshop (the job row lock only orders
            // entries of one job). The ID is taken; the phone makes a new one.
            return GarageErrors.Work.EntryIdTaken;
        }

        var dto = await _access.Builder.BuildAsync(scope, job, state, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    private static JobEvent EntryEvent(Job job, WorkEntry entry, string lineDescription) =>
        JobEvent.Record(
            job,
            entry.Kind == WorkEntryKind.Used ? JobEventKind.WorkRecorded : JobEventKind.WorkCorrected,
            [
                new JobFieldChange("line", null, lineDescription),
                new JobFieldChange("quantity", null, MoneyMath.FormatQuantity(entry.Quantity)),
            ],
            entry.MemberId,
            entry.CreatedAt);

    /// <summary>A retry of an entry already saved returns the Work tab; the same ID with other content is refused.</summary>
    private async Task<ErrorOr<JobWorkDto>?> RepeatedEntryAsync(
        RecordWorkEntryInput input,
        Job job,
        CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        var existing = await dbContext.WorkEntries
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.WorkshopId == scope.WorkshopId && e.Id == input.Entry.Id, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.JobId == job.Id && existing.HasSameContent(input.Entry, scope.MemberId)
            ? await _access.BuildWorkAsync(scope, job, cancellationToken)
            : GarageErrors.Work.EntryIdTaken;
    }

    private static ErrorOr<WorkEntry> CreateEntry(RecordWorkEntryInput input, Guid memberId, WorkState state)
    {
        var line = state.LiveLines.SingleOrDefault(l => l.Id == input.Entry.JobLineId);
        if (line is null)
        {
            return GarageErrors.Line.NotFound;
        }

        var declined = state.Decisions.TryGetValue(line.Id, out var latest) && latest.Decision == ApprovalLineDecision.Declined;
        if (declined && input.Entry.Kind == WorkEntryKind.Used && !input.ConfirmDeclined)
        {
            return GarageErrors.Work.DeclinedNeedsConfirmation;
        }

        if (state.UsedOf(line.Id) + input.Entry.Quantity < 0)
        {
            return GarageErrors.Work.NegativeTotal;
        }

        return WorkEntry.Create(line, input.Entry, memberId, declined, input.Now);
    }

    private async Task<ErrorOr<(JobEventKind Kind, List<JobFieldChange> Changes)>> AddLineAsync(
        LineChangeInput input,
        Job job,
        WorkState state,
        bool seesPrices,
        CancellationToken cancellationToken)
    {
        if (input.Draft is not { } draft)
        {
            return GarageErrors.Line.InvalidDescription;
        }

        if (!seesPrices && draft.UnitPricePaise.HasValue && draft.FavouriteId is null)
        {
            return GarageErrors.Line.PricesHidden;
        }

        var resolved = await ResolveInputAsync(input.Scope.WorkshopId, draft, null, seesPrices, cancellationToken);
        if (resolved.IsError)
        {
            return resolved.Errors;
        }

        var sortOrder = state.AllLines.Count == 0 ? 0 : state.AllLines.Max(l => l.SortOrder) + 1;
        var created = JobLine.Create(job, resolved.Value.Input, input.Scope.MemberId, sortOrder, input.Now);
        if (created.IsError)
        {
            return created.Errors;
        }

        var line = created.Value;
        if (resolved.Value.FavouriteId is { } favouriteId)
        {
            line.LinkFavourite(favouriteId);
        }

        dbContext.JobLines.Add(line);
        state.AllLines.Add(line);
        return (JobEventKind.LineAdded, [new JobFieldChange("line", null, line.Description)]);
    }

    private async Task<ErrorOr<(JobEventKind Kind, List<JobFieldChange> Changes)>> UpdateLineAsync(
        LineChangeInput input,
        WorkState state,
        bool seesPrices,
        CancellationToken cancellationToken)
    {
        var line = state.LiveLines.SingleOrDefault(l => l.Id == input.LineId);
        if (line is null || input.Draft is not { } draft)
        {
            return GarageErrors.Line.NotFound;
        }

        var resolved = await ResolveInputAsync(input.Scope.WorkshopId, draft, line, seesPrices, cancellationToken);
        if (resolved.IsError)
        {
            return resolved.Errors;
        }

        var changes = line.Update(resolved.Value.Input, input.Now);
        if (changes.IsError)
        {
            return changes.Errors;
        }

        if (resolved.Value.FavouriteId is { } favouriteId)
        {
            line.LinkFavourite(favouriteId);
        }

        var list = changes.Value;
        if (list.Count > 0)
        {
            list.Insert(0, new JobFieldChange("line", line.Description, line.Description));
        }

        return (JobEventKind.LineChanged, list);
    }

    private static ErrorOr<(JobEventKind Kind, List<JobFieldChange> Changes)> RemoveLine(LineChangeInput input, WorkState state)
    {
        var line = state.LiveLines.SingleOrDefault(l => l.Id == input.LineId);
        if (line is null)
        {
            return GarageErrors.Line.NotFound;
        }

        if (state.Entries.Any(e => e.JobLineId == line.Id))
        {
            return GarageErrors.Line.HasWork;
        }

        line.Remove(input.Now);
        return (JobEventKind.LineRemoved, [new JobFieldChange("line", line.Description, null)]);
    }

    /// <summary>
    /// The line to save. What staff typed is always kept. A favourite fills in only what was left empty (the reasons,
    /// and the price), and its price only when the favourite is newly chosen for the line: editing a line that already
    /// came from a favourite never puts the favourite's price back over the line's own. A mechanic who cannot see prices
    /// keeps the line's current price whatever the request says; only a line with no price takes a newly chosen
    /// favourite's.
    /// </summary>
    private async Task<ErrorOr<(JobLineInput Input, Guid? FavouriteId)>> ResolveInputAsync(
        Guid workshopId,
        JobLineDraft draft,
        JobLine? existing,
        bool seesPrices,
        CancellationToken cancellationToken)
    {
        if (draft.FavouriteId is { } favouriteId)
        {
            // Only a newly chosen favourite must still be offered. A line keeps the favourite it came from even after
            // the favourite is removed from the list, so editing that line never fails on it.
            var newlyChosen = existing is null || existing.FavouriteId != favouriteId;
            var favourite = await dbContext.Favourites
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    f => f.WorkshopId == workshopId && f.Id == favouriteId && (f.RemovedAt == null || !newlyChosen),
                    cancellationToken);
            if (favourite is null)
            {
                return GarageErrors.Line.FavouriteNotFound;
            }

            // A mechanic who cannot see prices never changes a price that is already set (an adviser set it): a
            // newly chosen favourite's price only fills a line that has none.
            var fillsPrice = newlyChosen && (seesPrices || existing?.UnitPricePaise is null);
            var fallback = fillsPrice ? favourite.UnitPricePaise : existing?.UnitPricePaise;
            var defaults = favourite.ToLineInput(draft.Quantity, draft.ReasonNeeded, draft.ImpactIfNotDone);
            return (new JobLineInput(
                draft.Kind,
                draft.Description,
                defaults.ReasonNeeded,
                defaults.ImpactIfNotDone,
                draft.Unit,
                draft.Quantity,
                seesPrices && draft.UnitPricePaise.HasValue ? draft.UnitPricePaise : fallback), favourite.Id);
        }

        var price = seesPrices ? draft.UnitPricePaise : existing?.UnitPricePaise;
        return (new JobLineInput(
            draft.Kind,
            draft.Description,
            draft.ReasonNeeded,
            draft.ImpactIfNotDone,
            draft.Unit,
            draft.Quantity,
            price), (Guid?)null);
    }

}
