using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

internal static class ApprovalAlerts
{
    /// <summary>Active members who are advisers, managers or the owner: the people who can act on an answer.</summary>
    public static Task<List<Guid>> AdvisersAndUpAsync(GarageDbContext dbContext, Guid workshopId, CancellationToken cancellationToken) =>
        dbContext.WorkshopMembers
            .AsNoTracking()
            .Where(m => m.WorkshopId == workshopId && m.Status == MembershipStatus.Active && m.Role != WorkshopRole.Mechanic)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
}
