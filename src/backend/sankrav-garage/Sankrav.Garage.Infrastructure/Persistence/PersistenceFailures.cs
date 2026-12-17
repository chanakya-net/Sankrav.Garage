using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Sankrav.Garage.Infrastructure.Persistence;

public static class PersistenceFailures
{
    public static DbUpdateConcurrencyException? GetRowConflict(Exception exception)
    {
        if (exception is not DbUpdateConcurrencyException concurrency)
        {
            return null;
        }

        if (concurrency.InnerException is DbException { SqlState: "40001" or "40P01" })
        {
            return null;
        }

        return concurrency;
    }

    /// <summary>
    /// True when another request held the rows this one needed: a lock wait past the lock timeout (55P03), a deadlock
    /// (40P01) or a serialization failure (40001). The caller only has to refresh and try again.
    /// </summary>
    public static bool IsLockContention(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException { SqlState: "55P03" or "40P01" or "40001" })
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsUniqueViolation(Exception exception) =>
        exception is DbUpdateException { InnerException: DbException { SqlState: "23505" } }
        || exception is DbException { SqlState: "23505" };

    public static bool IsAbortedTransaction(Exception exception) =>
        exception is DbException { SqlState: "25P02" };
}
