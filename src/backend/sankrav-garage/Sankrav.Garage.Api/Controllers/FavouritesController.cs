using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Application.Features.Work.Handlers;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>Saved parts and labour, and the owner's work settings.</summary>
[ApiController]
public sealed class FavouritesController(IMessageBus bus) : ControllerBase
{
    /// <summary>Mechanics can list favourites to pick one for a line; prices are left out when the owner hides them.</summary>
    [HttpGet("api/favourites")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<IReadOnlyList<FavouriteDto>>>(new ListFavouritesQuery(), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/favourites")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> Create([FromBody] FavouriteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<FavouriteDto>>(request.ToCommand(null), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }

    [HttpPut("api/favourites/{favouriteId:guid}")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> Update(
        Guid favouriteId,
        [FromBody] FavouriteRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<FavouriteDto>>(request.ToCommand(favouriteId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpDelete("api/favourites/{favouriteId:guid}")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> Remove(Guid favouriteId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(new RemoveFavouriteCommand(favouriteId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    [HttpGet("api/workshop/work-settings")]
    [RequireGaragePermission(GarageAction.WorkshopManage)]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<WorkSettingsDto>>(new GetWorkSettingsQuery(), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPut("api/workshop/work-settings")]
    [RequireGaragePermission(GarageAction.WorkshopManage)]
    public async Task<IActionResult> UpdateSettings([FromBody] WorkSettingsDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<WorkSettingsDto>>(
            new UpdateWorkSettingsCommand(request.ApprovalLinkDays, request.HidePricesFromMechanics),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

public sealed record FavouriteRequest(
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    long UnitPricePaise)
{
    public SaveFavouriteCommand ToCommand(Guid? favouriteId) =>
        new(favouriteId, Kind, Description, ReasonNeeded, ImpactIfNotDone, Unit, UnitPricePaise);
}
