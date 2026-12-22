using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Infrastructure.Hosting;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed partial class AccountWorker(IServiceScopeFactory scopes, ILogger<AccountWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicWork.RunAsync(TimeSpan.FromSeconds(5), true, TickAsync, ex => Failed(logger, ex.GetType().Name), stoppingToken);

    private async Task TickAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(50));
        await scope.ServiceProvider.GetRequiredService<AccountMaintenance>().RunAsync(timeout.Token);
        if (scope.ServiceProvider.GetService<AssignedAccount>() is { } assigned)
        {
            await assigned.ReportAsync(timeout.Token);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Garage account maintenance failed with {FailureType}.")]
    private static partial void Failed(ILogger logger, string failureType);
}

internal sealed class AccountMaintenance(
    GarageDbContext db, IProductIdentityClient client, IdentitySettings settings, TimeProvider clock,
    AccountInbox inbox, IServiceProvider services)
{
    internal async Task RunAsync(CancellationToken ct)
    {
        var holder = Guid.NewGuid();
        var acquired = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_lease VALUES(1,{holder},now()+interval '60 seconds')
            ON CONFLICT(id) DO UPDATE SET holder=excluded.holder,expires=excluded.expires
              WHERE identity_lease.expires<now()
            """, ct);
        if (acquired == 0)
        {
            return;
        }

        try
        {
            await CleanupAsync(ct);
            await TerminateAsync(ct);
            await services.GetRequiredService<ProtectionGate>().RunAsync(ct);
            await services.GetRequiredService<InvitationDelivery>().RunAsync(ct);
            await inbox.RepairAsync(client, ct);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync(
                $"UPDATE identity_lease SET expires=now() WHERE holder={holder}", CancellationToken.None);
        }
    }

    private async Task TerminateAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var batch = await db.Database.SqlQuery<Termination>($"""
            SELECT issuer AS issuer,subject AS subject,sid AS sid,attempts AS attempts
            FROM identity_terminations WHERE due<={now} ORDER BY due LIMIT 16
            """).ToListAsync(ct);
        foreach (var row in batch)
        {
            await row.SendAsync(db, client, clock, ct);
        }
    }

    private sealed record Backlog(long Events, long Terminations, long Signals, long Failed);

    private async Task CleanupAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cutoff = now.AddDays(-settings.RetentionDays);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM identity_attempts WHERE ctid IN (SELECT ctid FROM identity_attempts WHERE expires<={now} LIMIT 500);
            DELETE FROM identity_app_attempts WHERE ctid IN (SELECT ctid FROM identity_app_attempts WHERE expires<={now} LIMIT 500);
            DELETE FROM identity_tombstones WHERE ctid IN (SELECT ctid FROM identity_tombstones WHERE retain_until<={now} LIMIT 500);
            DELETE FROM identity_event_inbox WHERE ctid IN (SELECT ctid FROM identity_event_inbox WHERE applied<{cutoff} LIMIT 500);
            DELETE FROM identity_logout_inbox WHERE ctid IN (SELECT ctid FROM identity_logout_inbox WHERE received<{cutoff} LIMIT 500);
            """, ct);
        var counts = await db.Database.SqlQuery<Backlog>($"""
            SELECT (SELECT count(*) FROM identity_event_inbox WHERE applied IS NULL) AS events,
                   (SELECT count(*) FROM identity_terminations WHERE due IS NOT NULL) AS terminations,
                   (SELECT count(*) FROM identity_signals WHERE due IS NOT NULL) AS signals,
                   (SELECT count(*) FROM identity_signals WHERE failed)
                   + (SELECT count(*) FROM identity_terminations WHERE failed) AS failed
            """).SingleAsync(ct);
        Record("failed", counts.Failed);
        Record("events", counts.Events);
        Record("terminations", counts.Terminations);
        Record("signals", counts.Signals);
    }

    private static void Record(string kind, long count) =>
        IdentityMetrics.Pending.Record(count, new KeyValuePair<string, object?>("kind", kind));
}

internal sealed record Termination(string Issuer, string Subject, string Sid, int Attempts)
{
    internal async Task SendAsync(GarageDbContext db, IProductIdentityClient client, TimeProvider clock, CancellationToken ct)
    {
        DateTimeOffset? next = null;
        var failed = false;
        try
        {
            var receipt = await client.TerminateAsync(new Binding(Subject, Sid), ct);
            if (!receipt.Committed || receipt.Id != Sid)
            {
                throw new IdentityClientException("missing_receipt");
            }
        }
        catch (IdentityClientException ex) when (ProviderCall.Permanent(ex))
        {
            failed = true;
        }
        catch (Exception ex) when (ProviderCall.Transient(ex) && !ct.IsCancellationRequested)
        {
            next = Retry.Next(clock.GetUtcNow(), Attempts, ex);
        }

        await db.Database.ExecuteSqlAsync($"""
            UPDATE identity_terminations SET attempts=attempts+1,due={next},failed={failed},
                finished_at=CASE WHEN {next}::timestamptz IS NULL AND NOT {failed} THEN now() ELSE NULL END
            WHERE issuer={Issuer} AND subject={Subject} AND sid={Sid} AND due IS NOT NULL
            """, ct);
    }
}
