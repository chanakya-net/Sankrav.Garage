using Microsoft.EntityFrameworkCore;

namespace Sankrav.Garage.Infrastructure.Persistence.JobBook;

public static class JobNumberCounter
{
    /// <summary>
    /// Takes the next job number for a workshop. The counter row stays locked until the caller's transaction ends,
    /// so a rolled-back job gives its number back and committed numbers never repeat.
    /// </summary>
    public static async Task<long> NextAsync(GarageDbContext dbContext, Guid workshopId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        PostgresSessionSettings.EnsureOpenTransaction(dbContext);
        var values = await dbContext.Database
            .SqlQuery<long>(
                $"""
                INSERT INTO job_number_counters (workshop_id, last_value)
                VALUES ({workshopId}, 1)
                ON CONFLICT (workshop_id) DO UPDATE SET last_value = job_number_counters.last_value + 1
                RETURNING last_value AS "Value"
                """)
            .ToListAsync(cancellationToken);
        return values[0];
    }
}
