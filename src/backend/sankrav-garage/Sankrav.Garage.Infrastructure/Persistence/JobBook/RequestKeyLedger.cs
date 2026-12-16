using Microsoft.EntityFrameworkCore;

namespace Sankrav.Garage.Infrastructure.Persistence.JobBook;

public enum RequestKeyClaimOutcome
{
    /// <summary>This request owns the key; do the work and commit in the same transaction.</summary>
    Claimed = 1,

    /// <summary>The key was used before with the same content; return the stored result.</summary>
    Replay = 2,

    /// <summary>The key was used before with different content; refuse.</summary>
    Mismatch = 3,
}

public sealed record RequestKeyClaim(RequestKeyClaimOutcome Outcome, Guid ResultId);

public sealed record RequestKeyClaimInput(
    Guid WorkshopId,
    string Scope,
    Guid Key,
    string ContentHash,
    Guid ResultId,
    DateTimeOffset Now);

/// <summary>
/// Shared request-key store. The claim is inserted inside the caller's transaction, so the key, the work and
/// the stored result commit or roll back together. Concurrent retries with the same key wait on the unique
/// key until the first one finishes, then read its stored result.
/// </summary>
public static class RequestKeyLedger
{
    public static async Task<RequestKeyClaim> ClaimAsync(
        GarageDbContext dbContext,
        RequestKeyClaimInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(input);
        PostgresSessionSettings.EnsureOpenTransaction(dbContext);

        var hash = Convert.FromHexString(input.ContentHash);
        var inserted = await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO request_keys (workshop_id, scope, key, content_hash, result_id, created_at)
            VALUES ({input.WorkshopId}, {input.Scope}, {input.Key}, {hash}, {input.ResultId}, {input.Now})
            ON CONFLICT (workshop_id, scope, key) DO NOTHING
            """,
            cancellationToken);

        if (inserted == 1)
        {
            return new RequestKeyClaim(RequestKeyClaimOutcome.Claimed, input.ResultId);
        }

        var existing = await dbContext.RequestKeys
            .AsNoTracking()
            .Where(r => r.WorkshopId == input.WorkshopId && r.Scope == input.Scope && r.Key == input.Key)
            .Select(r => new { r.ContentHash, r.ResultId })
            .SingleAsync(cancellationToken);

        var sameContent = string.Equals(existing.ContentHash, input.ContentHash, StringComparison.OrdinalIgnoreCase);
        return new RequestKeyClaim(
            sameContent ? RequestKeyClaimOutcome.Replay : RequestKeyClaimOutcome.Mismatch,
            existing.ResultId);
    }
}
