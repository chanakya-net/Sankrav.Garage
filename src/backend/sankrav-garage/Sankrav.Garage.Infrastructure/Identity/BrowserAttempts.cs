using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.AspNetCore;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed class BrowserAttempts(GarageDbContext db, TimeProvider clock, AppCorrelation correlation) : IIdentityAttemptStore
{
    public async Task CreateAsync(string handleHash, string protectedAttempt, DateTimeOffset expires, CancellationToken ct)
    {
        // Preserve the app binding beside the package ciphertext across callback claim and staging.
        var payload = correlation.Start + ":" + protectedAttempt;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_attempts(handle,payload,expires) VALUES ({handleHash},{payload},{expires})
            """, ct);
    }

    public Task<string?> ClaimAsync(string handleHash, DateTimeOffset now, CancellationToken ct) =>
        ConsumeAsync(handleHash, 0, now, ct);

    public async Task<bool> StageAsync(string handleHash, string protectedEvidence, DateTimeOffset expires, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            UPDATE identity_attempts SET payload=split_part(payload,':',1) || ':' || {protectedEvidence},
              phase=2, expires=least(expires,{expires})
            WHERE handle={handleHash} AND phase=1 AND expires>{clock.GetUtcNow()} AND {expires}>{clock.GetUtcNow()}
            """, ct) == 1;

    public Task<string?> TakeAsync(string handleHash, DateTimeOffset now, CancellationToken ct) =>
        ConsumeAsync(handleHash, 2, now, ct);

    public async Task CancelAsync(string handleHash, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"UPDATE identity_attempts SET payload=NULL, phase=3 WHERE handle={handleHash}", ct);

    private async Task<string?> ConsumeAsync(string handle, int phase, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>($"""
            WITH candidate AS (
                SELECT handle,payload FROM identity_attempts WHERE handle={handle}
                AND phase={phase} AND expires>{now} FOR UPDATE
            )
            UPDATE identity_attempts a SET payload=CASE WHEN {phase}=0 THEN split_part(c.payload,':',1) ELSE NULL END,
              phase={phase + 1}
            FROM candidate c WHERE a.handle=c.handle RETURNING c.payload AS "Value"
            """).ToListAsync(ct);
        var value = rows.SingleOrDefault();
        if (value is null || value.IndexOf(':') is not >= 0)
        {
            return null;
        }

        var separator = value.IndexOf(':');
        if (phase == 2)
        {
            correlation.Completed = value[..separator];
        }

        return value[(separator + 1)..];
    }
}
