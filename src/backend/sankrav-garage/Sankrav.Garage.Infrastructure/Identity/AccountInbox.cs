using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.AspNetCore;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed class AccountInbox(
    GarageDbContext db, AccountState state, AccountEffects effects, IOpaqueTokenPrimitives tokens, TimeProvider clock) : IIdentityInbox
{
    public async Task<bool> CommitAsync(Delivery delivery, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(null, ct);
        if (delivery.Iss != stream.Issuer || stream.Quarantined)
        {
            return false;
        }

        foreach (var item in delivery.Events.OrderBy(e => e.Position))
        {
            if (!await ReceiveAsync(stream, item, ct))
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return await QuarantineAsync(ct);
            }
        }

        await DrainAsync(stream, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task<bool> ReceiveAsync(EventStream stream, LifecycleEvent item, CancellationToken ct)
    {
        var text = JsonSerializer.Serialize(item, ContractJson.Default.LifecycleEvent);
        var hash = tokens.HashToken(text);
        var now = clock.GetUtcNow();
        var rows = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_event_inbox(issuer,event_id,position,digest,payload,received)
            VALUES({stream.Issuer},{item.Id},{item.Position},{hash},{text},{now}) ON CONFLICT DO NOTHING
            """, ct);
        if (rows == 0)
        {
            // A library upgrade may change escaping or property order. Compare the signed facts
            // of the original event when the byte digest differs, without reapplying it.
            var previous = await db.Database.SqlQuery<string>($"""
                SELECT CASE WHEN digest={hash} THEN '' ELSE payload END AS "Value" FROM identity_event_inbox
                  WHERE issuer={stream.Issuer} AND event_id={item.Id} AND position={item.Position}
                """).SingleOrDefaultAsync(ct);
            return previous is not null && (previous.Length == 0 || Equivalent(item, previous));
        }

        if (item.Position <= stream.Position)
        {
            // A snapshot already reconciled this position. Keep review and retirement facts it cannot express.
            if (item.Type is "DeletionReviewRequested" or "AccountClosed" or "SessionRevoked" or "ProfileChanged")
            {
                await effects.ApplyAsync(item, ct);
            }

            await MarkAsync(item, ct);
        }
        else if (item.Position > stream.Position + 1 && item.Type is "SessionRevoked" or "AccountClosed"
            or "AccountDisabled" or "SecurityRevisionChanged")
        {
            // A gap must never delay a restrictive change. All these effects are monotonic and idempotent.
            await effects.ApplyAsync(item, ct);
        }

        return true;
    }

    private static bool Equivalent(LifecycleEvent item, string stored)
    {
        var prior = JsonSerializer.Deserialize(stored, ContractJson.Default.LifecycleEvent);
        return prior is not null && prior.Position == item.Position && prior.Id == item.Id && prior.Sub == item.Sub
            && prior.Type == item.Type && prior.OccurredAt == item.OccurredAt && prior.PayloadVersion == item.PayloadVersion
            && JsonElement.DeepEquals(prior.Payload, item.Payload);
    }

    private async Task DrainAsync(EventStream stream, CancellationToken ct)
    {
        var pending = await db.Database.SqlQuery<string>($"""
            SELECT payload AS "Value" FROM identity_event_inbox WHERE issuer={stream.Issuer}
              AND position>{stream.Position} ORDER BY position LIMIT 101
            """).ToListAsync(ct);
        var count = 0;
        foreach (var text in pending.Take(100))
        {
            var item = JsonSerializer.Deserialize(text, ContractJson.Default.LifecycleEvent)!;
            if (item.Position != stream.Position + 1)
            {
                break;
            }

            await effects.ApplyAsync(item, ct);
            await MarkAsync(item, ct);
            stream.Position = item.Position;
            count++;
        }

        var wasUncertain = stream.Uncertain;
        stream.Uncertain = count != pending.Count;
        if (!wasUncertain && stream.Uncertain && count < 100)
        {
            IdentityMetrics.Gaps.Add(1);
        }

        await db.SaveChangesAsync(ct);
    }

    private Task<int> MarkAsync(LifecycleEvent item, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE identity_event_inbox SET applied={clock.GetUtcNow()} WHERE issuer={state.Issuer} AND event_id={item.Id}
            """, ct);

    private async Task<bool> QuarantineAsync(CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_streams(issuer,position,uncertain,quarantined) VALUES({state.Issuer},0,true,true)
            ON CONFLICT(issuer) DO UPDATE SET uncertain=true,quarantined=true
            """, ct);
        return false;
    }

    // Account omits delivery of a sign-out to its origin but reserves its stream position.
    // Reconcile one short page before new business authority, without waiting for the next worker tick.
    internal async Task<bool> ReadyForGrantAsync(IProductIdentityClient client, CancellationToken ct)
    {
        var prior = await db.Set<EventStream>().AsNoTracking().SingleOrDefaultAsync(e => e.Issuer == state.Issuer, ct);
        if (prior is null || !prior.Uncertain || prior.Quarantined)
        {
            return prior?.Quarantined != true;
        }

        try
        {
            var page = await client.ReadSnapshotAsync(new SnapshotRequest(prior.Position, 32), ct);
            await ReconcilePageAsync(prior, page, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ProviderCall.Transient(ex) || ProviderCall.Permanent(ex)))
        {
            return false;
        }

        // Another replica may have advanced the cursor while the snapshot was in flight.
        return !await db.Set<EventStream>().AnyAsync(s => s.Issuer == state.Issuer && (s.Uncertain || s.Quarantined), ct);
    }

    internal async Task RepairAsync(IProductIdentityClient client, CancellationToken ct)
    {
        for (var page = 0; page < 3; page++)
        {
            db.ChangeTracker.Clear();
            if (!await RepairPageAsync(client, ct))
            {
                break;
            }
        }
    }

    private async Task<bool> RepairPageAsync(IProductIdentityClient client, CancellationToken ct)
    {
        var prior = await db.Set<EventStream>().AsNoTracking().SingleOrDefaultAsync(e => e.Issuer == state.Issuer, ct);
        if (prior is { Quarantined: true })
        {
            await RevokeQuarantineAsync(ct);
            return false;
        }

        if (prior is not { Uncertain: true })
        {
            return false;
        }

        var page = await client.ReadSnapshotAsync(new SnapshotRequest(prior.Position, 500), ct);
        return await ReconcilePageAsync(prior, page, ct);
    }

    private async Task<bool> ReconcilePageAsync(EventStream prior, Snapshot page, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(null, ct);
        if (stream.Position != prior.Position || stream.Quarantined)
        {
            return false;
        }

        await DrainAsync(stream, ct);
        foreach (var change in page.Items)
        {
            if (!stream.Uncertain || change.Position <= stream.Position)
            {
                continue;
            }

            if (change.Position != stream.Position + 1)
            {
                break;
            }

            var stored = await db.Database.SqlQuery<string>($"""
                SELECT payload AS "Value" FROM identity_event_inbox WHERE issuer={state.Issuer} AND position={change.Position}
                """).SingleOrDefaultAsync(ct);
            if (stored is not null)
            {
                var item = JsonSerializer.Deserialize(stored, ContractJson.Default.LifecycleEvent)!;
                await effects.ApplyAsync(item, ct);
                await MarkAsync(item, ct);
            }
            else
            {
                await effects.ReconcileAsync(change, ct);
            }

            stream.Position = change.Position;
        }

        await DrainAsync(stream, ct);
        if (stream.Uncertain && stream.Position == prior.Position)
        {
            // The provider returned no usable history. The missing subjects are unknown. Block all
            // sessions for the issuer immediately and sweep their rows in bounded groups.
            stream.Quarantined = true;
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return stream.Uncertain;
    }

    private async Task RevokeQuarantineAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(null, ct);
        if (!stream.Quarantined)
        {
            return;
        }

        var links = await db.Set<AccountLink>().FromSql($"""
            SELECT l.* FROM identity_links l JOIN identity_streams s ON l.issuer=s.issuer
              WHERE l.issuer={state.Issuer} AND (s.revoked_through IS NULL OR l.id>s.revoked_through)
              ORDER BY l.id LIMIT 32
            """).AsNoTracking().ToListAsync(ct);
        foreach (var link in links)
        {
            await state.RevokeAsync(link, null, null, clock.GetUtcNow(), ct);
        }

        if (links.Count > 0)
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE identity_streams SET revoked_through={links[^1].Id} WHERE issuer={state.Issuer}
                """, ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<bool> LogoutAsync(Logout logout, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(null, ct);
        if (logout.Iss != stream.Issuer || (logout.Sid is null && logout.Sub is null))
        {
            return false;
        }

        var hash = tokens.HashToken(JsonSerializer.Serialize(new { logout.Sub, logout.Sid }));
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_logout_inbox VALUES({stream.Issuer},{logout.Jti},{hash},{clock.GetUtcNow()})
            ON CONFLICT DO NOTHING
            """, ct);
        if (inserted == 0)
        {
            return await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM identity_logout_inbox WHERE issuer={stream.Issuer}
                  AND notice={logout.Jti} AND digest={hash}) AS "Value"
                """).SingleAsync(ct);
        }

        var subject = logout.Sub;
        if (logout.Sid is { } sid)
        {
            await state.RememberAsync(subject ?? "", sid, clock.GetUtcNow(), ct);
            subject ??= await db.Database.SqlQuery<string>($"""
                SELECT subject AS "Value" FROM identity_bindings WHERE issuer={stream.Issuer} AND sid={sid}
                """).SingleOrDefaultAsync(ct);
        }

        if (subject is not null)
        {
            await effects.RevokeAsync(subject, logout.Sid, ct);
        }

        await tx.CommitAsync(ct);
        return true;
    }
}
