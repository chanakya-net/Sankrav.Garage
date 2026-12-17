using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Work;

/// <summary>
/// The owner's "hide prices from mechanics" setting, for the actions that put priced work in front of the customer:
/// making an estimate version (which becomes what the customer is asked about) and sending or resending it. A mechanic
/// who cannot see prices does neither; an adviser prices, freezes and sends. Matches CanSendForApproval on the Work tab.
/// </summary>
public static class WorkPriceAccess
{
    public static async Task<ErrorOr<Success>> EnsureSeesPricesAsync(
        IJobWorkPersistence work,
        WorkshopScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Role != WorkshopRole.Mechanic)
        {
            return Result.Success;
        }

        var settings = await work.GetWorkSettingsAsync(scope.WorkshopId, cancellationToken);
        return settings.HidePricesFromMechanics ? GarageErrors.Approval.PricesHidden : Result.Success;
    }
}
