using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Sankrav.Garage.Infrastructure.Persistence;

public static class WorkshopTransactions
{
    /// <summary>
    /// Starts a transaction scoped to one workshop: row-level security sees only that workshop's rows
    /// for the life of the transaction, and the setting never leaks to the pooled connection.
    /// </summary>
    public static async Task<IDbContextTransaction> BeginWorkshopTransactionAsync(
        this DbContext dbContext,
        Guid workshopId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await dbContext.SetLocalConfigAsync(
                PostgresSessionSettings.WorkshopIdSetting,
                workshopId.ToString("D"),
                cancellationToken);
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    /// <summary>LIKE pattern that matches the term anywhere, with LIKE wildcards in the term escaped.</summary>
    public static string ContainsPattern(string term)
    {
        ArgumentNullException.ThrowIfNull(term);
        var escaped = term.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
        return $"%{escaped}%";
    }
}
