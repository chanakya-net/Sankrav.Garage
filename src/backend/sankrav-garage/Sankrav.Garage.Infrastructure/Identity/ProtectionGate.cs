using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;


internal sealed class ProtectionGate(GarageDbContext db, IProductIdentityClient client, TimeProvider clock, AccountInbox inbox)
{
    private const string Link = "LinkEstablished";
    private const string Protection = "ProtectedBusinessHistoryEstablished";

    internal Task<bool> ReadyAsync(CancellationToken ct) => inbox.ReadyForGrantAsync(client, ct);

    internal Task QueueLinkAsync(Guid id, CancellationToken ct) => QueueAsync(id, Link, ct);

    private Task<int> QueueAsync(Guid id, string kind, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_signals(link_id,kind,id,due) VALUES({id},{kind},{Guid.NewGuid()},{clock.GetUtcNow()})
            ON CONFLICT DO NOTHING
            """, ct);

    internal async Task<bool> EnsureAsync(AccountLink link, CancellationToken ct)
    {
        if (link.ProtectionAcknowledgedAt.HasValue)
        {
            return true;
        }

        if (await db.Set<EventStream>().AnyAsync(s => s.Issuer == link.Issuer && (s.Uncertain || s.Quarantined), ct))
        {
            return false;
        }

        if (link.LinkAcknowledgedAt is null && !await EnsureSignalAsync(link.Id, Link, ct))
        {
            return false;
        }

        await QueueAsync(link.Id, Protection, ct);
        return await EnsureSignalAsync(link.Id, Protection, ct);
    }

    private async Task<bool> EnsureSignalAsync(Guid id, string kind, CancellationToken ct)
    {
        var item = await Query().SingleAsync(i => i.Link == id && i.Kind == kind, ct);
        if (item.Due is null)
        {
            return !item.Failed;
        }

        // Explicit business actions may retry immediately, except during a provider throttle.
        return !item.Failed && !(item.RetryAfter > clock.GetUtcNow()) && await SendAsync(item, ct);
    }

    internal async Task RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await Query().Where(s => s.Due <= now).OrderBy(s => s.Due).Take(16).ToListAsync(ct);
        foreach (var item in due)
        {
            await SendAsync(item, ct);
        }
    }

    private sealed record Work(
        Guid Id, Guid Link, string Subject, string Kind, int Attempts, DateTimeOffset? Due, DateTimeOffset? RetryAfter, bool Failed);

    private IQueryable<Work> Query() => db.Database.SqlQuery<Work>($"""
        SELECT s.id AS id, s.link_id AS link, l.subject AS subject, s.kind AS kind, s.attempts,s.due,s.retry_after,s.failed
        FROM identity_signals s JOIN identity_links l ON s.link_id=l.id
        """);

    private async Task<bool> SendAsync(Work item, CancellationToken ct)
    {
        try
        {
            var signal = new Signal(item.Id.ToString("D"), item.Subject, item.Kind);
            var receipt = await client.SignalAsync(signal, ct);
            if (!receipt.Committed || receipt.Id != signal.Id)
            {
                throw new IdentityClientException("missing_receipt");
            }

            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlAsync($"""
                WITH sent AS (UPDATE identity_signals SET due=NULL,retry_after=NULL,failed=false
                  WHERE id={item.Id} RETURNING link_id,kind)
                UPDATE identity_links SET link_acknowledged_at=coalesce(link_acknowledged_at,{now})
                  FROM sent WHERE identity_links.id=sent.link_id AND sent.kind={Link}
                """, ct);
            return true;
        }
        catch (IdentityClientException ex) when (ProviderCall.Permanent(ex))
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE identity_signals SET attempts=attempts+1,due=NULL,failed=true WHERE id={item.Id} AND due IS NOT NULL
                """, ct);
            return false;
        }
        catch (Exception ex) when (ProviderCall.Transient(ex) && !ct.IsCancellationRequested)
        {
            var due = Retry.Next(clock.GetUtcNow(), item.Attempts, ex);
            DateTimeOffset? throttle = ex is IdentityClientException { RetryAfterSeconds: > 0 } ? due : null;
            await db.Database.ExecuteSqlAsync($"""
                UPDATE identity_signals SET attempts=attempts+1,due=greatest({due},retry_after),
                  retry_after=greatest({throttle}::timestamptz,retry_after) WHERE id={item.Id} AND due IS NOT NULL
                """, ct);
            return false;
        }
    }

    internal async Task<bool> MarkAsync(Guid linkId, DateTimeOffset now, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            UPDATE identity_links l SET protection_acknowledged_at=coalesce(protection_acknowledged_at,{now})
            WHERE id={linkId} AND NOT retired AND link_acknowledged_at IS NOT NULL
              AND EXISTS(SELECT FROM identity_signals WHERE link_id=l.id AND kind={Protection} AND due IS NULL AND NOT failed)
            """, ct) == 1;
}

internal static class Retry
{
    internal static DateTimeOffset Next(DateTimeOffset now, int attempts, Exception ex) =>
        now.AddSeconds(ex is IdentityClientException { RetryAfterSeconds: > 0 } error
            ? error.RetryAfterSeconds.Value : Math.Min(3600, 2 << Math.Min(11, attempts)));
}
