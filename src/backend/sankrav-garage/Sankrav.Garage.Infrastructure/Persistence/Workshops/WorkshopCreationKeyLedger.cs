using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Infrastructure.Persistence.JobBook;

namespace Sankrav.Garage.Infrastructure.Persistence.Workshops;

public sealed record WorkshopCreationKeyClaimInput(
    Guid StaffUserId,
    Guid Key,
    string ContentHash,
    Guid WorkshopId,
    DateTimeOffset Now);

/// <summary>
/// Claims a create-workshop request key for one user. The claim is the first write of the creating transaction,
/// so the key, the workshop, the owner membership and the session commit or roll back together. A concurrent
/// request with the same user and key waits on the primary key until the first commits, then reads its result;
/// if the first rolls back, the waiting request claims the key itself. Another user's identical key is a
/// different primary key, and row-level security hides every other user's keys.
/// </summary>
public static class WorkshopCreationKeyLedger
{
    public static async Task<RequestKeyClaim> ClaimAsync(
        GarageDbContext dbContext,
        WorkshopCreationKeyClaimInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(input);
        PostgresSessionSettings.EnsureOpenTransaction(dbContext);

        var hash = Convert.FromHexString(input.ContentHash);
        var inserted = await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO workshop_creation_keys (staff_user_id, key, content_hash, workshop_id, created_at)
            VALUES ({input.StaffUserId}, {input.Key}, {hash}, {input.WorkshopId}, {input.Now})
            ON CONFLICT (staff_user_id, key) DO NOTHING
            """,
            cancellationToken);

        if (inserted == 1)
        {
            return new RequestKeyClaim(RequestKeyClaimOutcome.Claimed, input.WorkshopId);
        }

        var existing = await dbContext.WorkshopCreationKeys
            .AsNoTracking()
            .Where(k => k.StaffUserId == input.StaffUserId && k.Key == input.Key)
            .Select(k => new { k.ContentHash, k.WorkshopId })
            .SingleAsync(cancellationToken);

        var sameContent = string.Equals(existing.ContentHash, input.ContentHash, StringComparison.OrdinalIgnoreCase);
        return new RequestKeyClaim(
            sameContent ? RequestKeyClaimOutcome.Replay : RequestKeyClaimOutcome.Mismatch,
            existing.WorkshopId);
    }
}
