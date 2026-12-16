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

    public static bool IsUniqueViolation(Exception exception) =>
        exception is DbUpdateException { InnerException: DbException { SqlState: "23505" } }
        || exception is DbException { SqlState: "23505" };

    public static bool IsAbortedTransaction(Exception exception) =>
        exception is DbException { SqlState: "25P02" };
}
