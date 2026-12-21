using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;

internal static class IdentityMetrics
{
    internal static readonly Meter Meter = new("Sankrav.Garage.Identity");
    internal static readonly Counter<long> Outcomes = Meter.CreateCounter<long>("garage.identity.outcomes");
    internal static readonly Histogram<double> Status = Meter.CreateHistogram<double>("garage.identity.status.duration", "ms");
    internal static readonly Histogram<long> Pending = Meter.CreateHistogram<long>("garage.identity.pending");
    internal static readonly Counter<long> Gaps = Meter.CreateCounter<long>("garage.identity.gaps");
}

internal sealed class AccountUnavailableException : Exception;

internal sealed class Evidence
{
    public required StaffSession Session { get; init; }
    public required AccountLink Link { get; init; }
    public bool Uncertain { get; init; }
}
internal sealed record Confirmation(DateTimeOffset Verified, DateTimeOffset Expires, long ContactVersion);

internal static class ProviderCall
{
    internal static bool Transient(Exception ex) =>
        ex is IdentityClientException { StatusCode: null or 408 or 429 or >= 500 }
            or IOException or TimeoutException or HttpRequestException or OperationCanceledException;

    internal static bool Permanent(Exception ex) => ex is IdentityClientException && !Transient(ex);

    internal static async Task<Confirmation?> CheckAsync(
        IProductIdentityClient client, Binding binding, long revision, TimeProvider clock, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var response = await client.CheckAsync(new StatusRequest([binding]), ct);
            var now = clock.GetUtcNow();
            var item = response.Items.Single();
            if (response.EvaluatedAtUtc <= now.AddSeconds(-300))
            {
                throw new AccountUnavailableException();
            }

            if (!item.Active || item.Revision != revision || item.ExpiresAt is not { } expiry || expiry <= now.ToUnixTimeSeconds())
            {
                return null;
            }

            var verified = response.EvaluatedAtUtc > now ? now : response.EvaluatedAtUtc;
            return new Confirmation(verified, DateTimeOffset.FromUnixTimeSeconds(expiry), item.ContactVersion!.Value);
        }
        catch (Exception ex) when ((Transient(ex) || Permanent(ex)) && !ct.IsCancellationRequested)
        {
            throw new AccountUnavailableException();
        }
        finally
        {
            IdentityMetrics.Status.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}

// The task owns a scope independent of the first caller. Disconnecting one waiter never cancels the others.
internal sealed class StatusGate(IServiceScopeFactory scopes, TimeProvider clock)
{
    private readonly ConcurrentDictionary<(Guid, string, long), Lazy<Task<bool>>> _checks = new();

    internal async Task<bool> VerifyAsync(Evidence evidence, CancellationToken ct)
    {
        var session = evidence.Session;
        var now = clock.GetUtcNow();
        if (session.ProviderExpiresAt <= now)
        {
            return false;
        }

        if (!evidence.Uncertain && session.StatusVerifiedAt > now.AddSeconds(-300))
        {
            return true;
        }

        var key = (evidence.Link.Id, session.ProviderSid, session.ProviderRevision);
        var pending = _checks.GetOrAdd(key, _ => new Lazy<Task<bool>>(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                return await scope.ServiceProvider.GetRequiredService<EvidenceWriter>().CheckAsync(evidence, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                throw new AccountUnavailableException();
            }
            finally
            {
                _checks.TryRemove(key, out var removed);
            }
        }));
        return await pending.Value.WaitAsync(ct);
    }
}

internal sealed class EvidenceWriter(GarageDbContext db, AccountState state, IProductIdentityClient client, TimeProvider clock)
{
    internal async Task<bool> CheckAsync(Evidence evidence, CancellationToken ct)
    {
        var session = evidence.Session;
        var link = evidence.Link;
        var sid = session.ProviderSid;
        // An older read can reach the gate just after another waiter committed and removed its task.
        // Consult the committed evidence before starting another provider call on that stale path.
        if (!evidence.Uncertain && await AlreadyVerifiedAsync(session, ct))
        {
            return true;
        }

        var status = await ProviderCall.CheckAsync(client, new Binding(link.Subject, sid), session.ProviderRevision, clock, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await state.LockAsync(link.Subject, ct);
        if (status is null)
        {
            var now = clock.GetUtcNow();
            await state.RevokeAsync(link, sid, null, now, ct);
            await state.RememberAsync(link.Subject, sid, now, ct);
            await tx.CommitAsync(ct);
            return false;
        }

        if (status.ContactVersion > link.ContactVersion)
        {
            await db.StaffUsers.Where(u => u.Id == link.StaffUserId &&
                db.Set<AccountLink>().Any(l => l.Id == link.Id && l.ContactVersion < status.ContactVersion))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailVerified, false), ct);
            await tx.CommitAsync(ct);
            return false;
        }

        await state.UserScopeAsync(link.StaffUserId, ct);
        await db.SetLocalConfigAsync("app.evidence_sid", sid, ct);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE staff_sessions SET status_verified_at=greatest(status_verified_at,{status.Verified}),
              provider_expires_at=CASE WHEN status_verified_at <= {status.Verified} THEN {status.Expires} ELSE provider_expires_at END
            WHERE identity_link_id={link.Id} AND provider_sid={sid} AND provider_revision={session.ProviderRevision}
              AND revoked_at IS NULL AND consumed_at IS NULL AND provider_expires_at>{clock.GetUtcNow()}
            """, ct);
        await tx.CommitAsync(ct);
        return updated > 0;
    }

    private async Task<bool> AlreadyVerifiedAsync(StaffSession session, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await state.UserScopeAsync(session.StaffUserId, ct);
        var threshold = clock.GetUtcNow().AddSeconds(-300);
        var confirmed = await db.StaffSessions.AsNoTracking().AnyAsync(s => s.Id == session.Id
            && s.StatusVerifiedAt > threshold && s.ConsumedAt == null && s.RevokedAt == null
            && !db.Set<EventStream>().Any(stream => stream.Issuer == state.Issuer && (stream.Uncertain || stream.Quarantined)), ct);
        await tx.CommitAsync(ct);
        return confirmed;
    }
}

internal sealed class SessionEvidence(GarageDbContext db, AccountState state, StatusGate gate, TimeProvider clock)
{
    internal IQueryable<Evidence> Valid(DateTimeOffset now) =>
        from s in db.StaffSessions.AsNoTracking()
        join u in db.StaffUsers.AsNoTracking() on s.StaffUserId equals u.Id
        join l in db.Set<AccountLink>().AsNoTracking() on s.IdentityLinkId equals l.Id
        where !db.Set<EventStream>().Any(stream => stream.Issuer == l.Issuer && stream.Quarantined)
            && l.Issuer == state.Issuer && !l.Retired && l.StaffUserId == u.Id && !u.CentrallyBlocked
            && s.ProviderRevision >= u.MinimumRevision && s.ProviderExpiresAt > now
            && u.IsActive && u.EmailVerified && s.SecurityVersion == u.SecurityVersion
            && s.ExpiresAt > now && s.RevokedAt == null && s.ConsumedAt == null
        select new Evidence
        {
            Session = s,
            Link = l,
            Uncertain = db.Set<EventStream>().Any(e => e.Issuer == l.Issuer && (e.Uncertain || e.Quarantined)),
        };

    internal async Task<Evidence?> ForHashAsync(string hash, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SetLocalConfigAsync(PostgresSessionSettings.SessionRefreshHashSetting, hash, ct);
        var result = await Valid(clock.GetUtcNow()).SingleOrDefaultAsync(e => e.Session.RefreshHash == hash, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal Task<bool> CheckAsync(Evidence evidence, CancellationToken ct) => gate.VerifyAsync(evidence, ct);
}
