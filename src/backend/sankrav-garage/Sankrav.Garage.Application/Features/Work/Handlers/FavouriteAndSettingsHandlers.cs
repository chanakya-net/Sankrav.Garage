using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Application.Features.Work.Handlers;

public sealed record ListFavouritesQuery;

public sealed record SaveFavouriteCommand(
    Guid? FavouriteId,
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    long UnitPricePaise);

public sealed record RemoveFavouriteCommand(Guid FavouriteId);

public sealed class SaveFavouriteCommandValidator : AbstractValidator<SaveFavouriteCommand>
{
    public SaveFavouriteCommandValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Description).NotEmpty().MaximumLength(JobLine.DescriptionMaxLength);
        RuleFor(x => x.ReasonNeeded).MaximumLength(JobLine.ReasonMaxLength);
        RuleFor(x => x.ImpactIfNotDone).MaximumLength(JobLine.ReasonMaxLength);
        RuleFor(x => x.Unit).NotEmpty().MaximumLength(JobLine.UnitMaxLength);
        RuleFor(x => x.UnitPricePaise).InclusiveBetween(0, MoneyMath.MaxUnitPricePaise);
    }
}

public sealed class FavouriteHandler(
    IJobWorkPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<IReadOnlyList<FavouriteDto>>> Handle(ListFavouritesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var list = await persistence.ListFavouritesAsync(scope.Value, cancellationToken);
        return ErrorOrFactory.From(list);
    }

    public async Task<ErrorOr<FavouriteDto>> Handle(SaveFavouriteCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var input = new JobLineInput(
            command.Kind,
            command.Description,
            command.ReasonNeeded,
            command.ImpactIfNotDone,
            command.Unit,
            1m,
            command.UnitPricePaise);
        return await persistence.SaveFavouriteAsync(
            scope.Value,
            command.FavouriteId,
            input,
            timeProvider.GetUtcNow(),
            cancellationToken);
    }

    public async Task<ErrorOr<Success>> Handle(RemoveFavouriteCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.RemoveFavouriteAsync(scope.Value, command.FavouriteId, timeProvider.GetUtcNow(), cancellationToken);
    }
}

public sealed record GetWorkSettingsQuery;

public sealed record UpdateWorkSettingsCommand(int ApprovalLinkDays, bool HidePricesFromMechanics);

public sealed class UpdateWorkSettingsCommandValidator : AbstractValidator<UpdateWorkSettingsCommand>
{
    public UpdateWorkSettingsCommandValidator()
    {
        RuleFor(x => x.ApprovalLinkDays).InclusiveBetween(ApprovalRequest.MinLinkDays, ApprovalRequest.MaxLinkDays);
    }
}

public sealed class WorkSettingsHandler(
    IJobWorkPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<WorkSettingsDto>> Handle(GetWorkSettingsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError ? scope.Errors : await persistence.GetWorkSettingsAsync(scope.Value.WorkshopId, cancellationToken);
    }

    public async Task<ErrorOr<WorkSettingsDto>> Handle(UpdateWorkSettingsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.UpdateWorkSettingsAsync(
                scope.Value.WorkshopId,
                new WorkSettingsDto(command.ApprovalLinkDays, command.HidePricesFromMechanics),
                timeProvider.GetUtcNow(),
                cancellationToken);
    }
}
