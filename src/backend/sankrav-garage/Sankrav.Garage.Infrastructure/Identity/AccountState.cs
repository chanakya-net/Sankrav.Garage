using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.Client;

namespace Sankrav.Garage.Infrastructure.Identity;

// Orders mutations against event application. Session changes take a shared stream lock then a per-person lock.
// Receivers take the exclusive stream lock. Neither path holds database locks over a network call.
internal sealed class AccountState(
    GarageDbContext db, IOptions<IdentityClientOptions> options, IdentitySettings settings, Npgsql.NpgsqlDataSource source,
    IProductIdentityClient client, TimeProvider clock)
{
    internal ValueTask<Npgsql.NpgsqlConnection> OpenAsync(CancellationToken ct) => source.OpenConnectionAsync(ct);

    internal string Issuer => options.Value.Issuer;

    internal async Task<EventStream> LockAsync(string? subject, CancellationToken ct)
    {
        PostgresSessionSettings.EnsureOpenTransaction(db);
        var stream = db.Set<EventStream>().Where(x => x.Issuer == Issuer);
        if (subject is null)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO identity_streams(issuer,position,uncertain,quarantined)
                VALUES({Issuer},0,false,false) ON CONFLICT DO NOTHING
                """, ct);
            return (await stream.ForUpdate().LockSingleOrDefaultAsync(db, ct))!;
        }

        var shared = await stream.AsNoTracking().ForShare().SingleOrDefaultAsync(ct);
        if (shared is null)
        {
            shared = await LockAsync(null, ct);
        }

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({subject}, 1103))", ct);
        return shared;
    }

    internal Task UserScopeAsync(Guid id, CancellationToken ct) => db.SetLocalConfigsAsync(
        [(PostgresSessionSettings.WorkshopIdSetting, ""), (PostgresSessionSettings.StaffUserIdSetting, id.ToString("D"))], ct);

    internal Task<bool> BlockedAsync(string subject, string sid, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM identity_tombstones WHERE issuer={Issuer} AND subject IN ('',{subject})
                AND sid={sid}) AS "Value"
            """).SingleAsync(ct);

    internal async Task RevokeAsync(AccountLink link, string? sid, long? below, DateTimeOffset now, CancellationToken ct)
    {
        await UserScopeAsync(link.StaffUserId, ct);
        await db.Database.ExecuteSqlAsync($"""
            WITH removed AS (
              UPDATE staff_sessions SET revoked_at={now}, revocation_reason='central'
              WHERE identity_link_id={link.Id} AND revoked_at IS NULL
                AND ({sid}::text IS NULL OR provider_sid={sid})
                AND ({below}::bigint IS NULL OR provider_revision<{below})
              RETURNING family_id
            ) DELETE FROM device_push_tokens WHERE session_family_id IN (SELECT family_id FROM removed)
            """, ct);
    }

    internal Task RememberAsync(string subject, string sid, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_tombstones VALUES({Issuer},{subject},{sid},{now.AddDays(settings.RetentionDays)})
            ON CONFLICT(issuer,subject,sid) DO UPDATE SET retain_until=greatest(identity_tombstones.retain_until,excluded.retain_until)
            """, ct);

    internal async Task<bool> SignOutAsync(AccountLink link, string sid, DateTimeOffset now, CancellationToken ct)
    {
        await RevokeAsync(link, sid, null, now, ct);
        await RememberAsync(link.Subject, sid, now, ct);
        // Reserve the first delivery for this request. A crash leaves durable work for the worker.
        return await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_terminations(issuer,subject,sid,due) VALUES({Issuer},{link.Subject},{sid},{now.AddSeconds(10)})
            ON CONFLICT DO NOTHING
            """, ct) == 1;
    }

    // Finish the prior central session before rendering the next Account MFA form. Otherwise
    // revocation mid-form can invalidate the provider's antiforgery cookie. No locks cross this call.
    internal async Task DeliverAfterCommitAsync(string subject, string sid, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var pending = new Termination(Issuer, subject, sid, 0);
        try
        {
            await pending.SendAsync(db, client, clock, timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // The worker retries the same binding. Never roll back local sign-out.
        }
    }
}
