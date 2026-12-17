using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// The one order for "the newest request on a job". A replaced request is never the newest (its replacement was sent
/// after it), so replaced rows go last before the send time is compared. Two requests sent in the same clock tick
/// then never put the replaced one first, whatever their IDs; the ID only breaks ties between rows of equal standing.
/// </summary>
internal static class ApprovalRequestOrder
{
    public static IOrderedQueryable<ApprovalRequest> NewestFirst(this IQueryable<ApprovalRequest> requests) =>
        requests
            .OrderBy(r => r.Status == ApprovalRequestStatus.Replaced ? 1 : 0)
            .ThenByDescending(r => r.SentAt)
            .ThenByDescending(r => r.Id);
}
