using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Favourite lines and the owner's work settings (approval link length, hiding prices from mechanics).</summary>
internal sealed class WorkSettingsStore(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    ApprovalMessageLookup whatsApp)
{
    private readonly WorkDtoBuilder _builder = new(dbContext, whatsApp);

    public async Task<IReadOnlyList<FavouriteDto>> ListFavouritesAsync(WorkshopScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var seesPrices = await _builder.CanSeePricesAsync(scope, cancellationToken);
        var list = await dbContext.Favourites
            .AsNoTracking()
            .Where(f => f.WorkshopId == scope.WorkshopId && f.RemovedAt == null)
            .OrderBy(f => f.Description)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return list.Select(f => ToFavouriteDto(f, seesPrices)).ToArray();
    }

    public async Task<ErrorOr<FavouriteDto>> SaveFavouriteAsync(
        WorkshopScope scope,
        Guid? favouriteId,
        JobLineInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        Favourite favourite;
        if (favouriteId is { } id)
        {
            var existing = await dbContext.Favourites
                .Where(f => f.WorkshopId == scope.WorkshopId && f.Id == id && f.RemovedAt == null)
                .ForNoKeyUpdate()
                .LockSingleOrDefaultAsync(dbContext, cancellationToken);
            if (existing is null)
            {
                return GarageErrors.Favourite.NotFound;
            }

            var updated = existing.Update(input, now);
            if (updated.IsError)
            {
                return updated.Errors;
            }

            favourite = existing;
        }
        else
        {
            var created = Favourite.Create(scope.WorkshopId, input, scope.MemberId, now);
            if (created.IsError)
            {
                return created.Errors;
            }

            favourite = created.Value;
            dbContext.Favourites.Add(favourite);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToFavouriteDto(favourite, seesPrices: true);
    }

    public async Task<ErrorOr<Success>> RemoveFavouriteAsync(
        WorkshopScope scope,
        Guid favouriteId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var favourite = await dbContext.Favourites
            .Where(f => f.WorkshopId == scope.WorkshopId && f.Id == favouriteId && f.RemovedAt == null)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (favourite is null)
        {
            return GarageErrors.Favourite.NotFound;
        }

        favourite.Remove(now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    public async Task<WorkSettingsDto> GetWorkSettingsAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var settings = await dbContext.WorkshopDocumentSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.WorkshopId == workshopId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return settings is null
            ? new WorkSettingsDto(ApprovalRequest.DefaultLinkDays, false)
            : new WorkSettingsDto(settings.ApprovalLinkDays, settings.HidePricesFromMechanics);
    }

    public async Task<ErrorOr<WorkSettingsDto>> UpdateWorkSettingsAsync(
        Guid workshopId,
        WorkSettingsDto settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // The first save for a workshop inserts the row. Two first saves at once (or one racing a Stage 4 document
        // settings save) meet on the primary key; the loser starts again, finds the row and locks it.
        return await FirstInsertRetry.RunAsync(
            dbContext,
            () => SaveWorkSettingsAsync(workshopId, settings, now, cancellationToken));
    }

    private async Task<ErrorOr<WorkSettingsDto>> SaveWorkSettingsAsync(
        Guid workshopId,
        WorkSettingsDto settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        // The settings row is shared with the Stage 4 document settings; lock it like DocumentLinkStore does, so two
        // saves never overwrite each other's fields.
        var row = await dbContext.WorkshopDocumentSettings
            .Where(s => s.WorkshopId == workshopId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (row is null)
        {
            row = WorkshopDocumentSettings.Defaults(workshopId, now);
            dbContext.WorkshopDocumentSettings.Add(row);
        }

        var updated = row.UpdateWorkSettings(settings.ApprovalLinkDays, settings.HidePricesFromMechanics, now);
        if (updated.IsError)
        {
            return updated.Errors;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new WorkSettingsDto(row.ApprovalLinkDays, row.HidePricesFromMechanics);
    }

    private static FavouriteDto ToFavouriteDto(Favourite favourite, bool seesPrices) =>
        new(
            favourite.Id,
            favourite.Kind,
            favourite.Description,
            favourite.ReasonNeeded,
            favourite.ImpactIfNotDone,
            favourite.Unit,
            seesPrices ? favourite.UnitPricePaise : null);
}
