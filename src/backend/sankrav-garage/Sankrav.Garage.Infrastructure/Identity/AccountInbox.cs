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
            return await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM identity_event_inbox WHERE issuer={stream.Issuer}
                  AND event_id={item.Id} AND position={item.Position} AND digest={hash}) AS "Value"
                """).SingleAsync(ct);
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

        stream.Uncertain = count != pending.Count;
        if (stream.Uncertain)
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
            INSERT INTO identity_streams VALUES({state.Issuer},0,true,true)
            ON CONFLICT(issuer) DO UPDATE SET uncertain=true,quarantined=true
            """, ct);
        return false;
    }

    internal async Task RepairAsync(IProductIdentityClient client, CancellationToken ct)
    {
        var prior = await db.Set<EventStream>().AsNoTracking().SingleOrDefaultAsync(e => e.Issuer == state.Issuer, ct);
        if (prior is not { Uncertain: true, Quarantined: false })
        {
            return;
        }

        var page = await client.ReadSnapshotAsync(new SnapshotRequest(prior.Position, 100), ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(null, ct);
        if (stream.Position != prior.Position || stream.Quarantined)
        {
            return;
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
