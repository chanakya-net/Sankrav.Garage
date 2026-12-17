using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// The one way a change to a saved customer is recorded, whichever screen made it: the masked change rows (which the
/// approval flag reads) and a "customer changed" entry on each of that customer's open jobs.
/// </summary>
internal static class CustomerChangeLog
{
    public static async Task RecordAsync(
        GarageDbContext dbContext,
        IReadOnlyList<CustomerChange> changes,
        CancellationToken cancellationToken)
    {
        if (changes.Count == 0)
        {
            return;
        }

        dbContext.CustomerChanges.AddRange(changes);
        foreach (var group in changes.GroupBy(c => c.CustomerId))
        {
            var first = group.First();
            var history = group.Select(c => new JobFieldChange(c.Field, c.FromMasked, c.ToMasked)).ToArray();
            var openJobIds = await dbContext.Jobs
                .Where(j => j.WorkshopId == first.WorkshopId
                    && j.CustomerId == group.Key
                    && j.WorkStatus != JobWorkStatus.Delivered
                    && j.WorkStatus != JobWorkStatus.Cancelled)
                .Select(j => j.Id)
                .ToListAsync(cancellationToken);
            dbContext.JobEvents.AddRange(openJobIds.Select(jobId => JobEvent.RecordForJob(
                first.WorkshopId,
                jobId,
                JobEventKind.CustomerChanged,
                history,
                first.MemberId,
                first.At)));
        }
    }
}
