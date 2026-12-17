using Microsoft.EntityFrameworkCore;

namespace Sankrav.Garage.Infrastructure.Persistence;

/// <summary>
/// For a save that inserts a workshop's single row the first time and locks and updates it after that (the shared
/// workshop_document_settings row). Two first saves at once cannot lock a row that is not there yet, so both insert
/// and meet on the primary key. The loser starts again in a fresh transaction, finds the winner's row and locks it.
/// </summary>
internal static class FirstInsertRetry
{
    public static async Task<T> RunAsync<T>(DbContext dbContext, Func<Task<T>> save)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(save);
        try
        {
            return await save();
        }
        catch (DbUpdateException ex) when (PersistenceFailures.IsUniqueViolation(ex))
        {
            dbContext.ChangeTracker.Clear();
            return await save();
        }
    }
}
