using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Infrastructure.Hosting;
using Sankrav.Garage.Infrastructure.Persistence;

namespace Sankrav.Garage.Infrastructure.Identity;

/// <summary>
/// Housekeeping every five minutes, apart from the five-second deliveries in <see cref="AccountWorker"/>. Nothing waits
/// for it: every read already refuses an expired attempt.
/// </summary>
internal sealed partial class AccountCleanupWorker(IServiceScopeFactory scopes, ILogger<AccountCleanupWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicWork.RunAsync(Interval, true, RunOnceAsync, ex => Failed(logger, ex.GetType().Name), stoppingToken);

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountCleanup>().RunAsync(ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Garage account cleanup failed with {FailureType}.")]
    private static partial void Failed(ILogger logger, string failureType);
}

/// <summary>Removes expired sign-in records and measures the delivery backlog. Safe on several replicas at once.</summary>
internal sealed class AccountCleanup(GarageDbContext db, IdentitySettings settings, TimeProvider clock)
{
    private const int BatchSize = 500;

    // Enough for 30,000 rows per table in one run, so a burst of abandoned sign-ins cannot outgrow the cleanup.
    private const int MaxBatchesPerRun = 60;

    private sealed record Backlog(long Events, long Terminations, long Signals, long Failed);

    internal async Task RunAsync(CancellationToken ct)
    {
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            // Fewer rows than one full batch in total means that no table has more to remove.
            if (await DeleteBatchAsync(ct) < BatchSize)
            {
                break;
            }
        }

        await MeasureAsync(ct);
    }

    private Task<int> DeleteBatchAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cutoff = now.AddDays(-settings.RetentionDays);
        return db.Database.ExecuteSqlAsync($"""
            DELETE FROM identity_attempts WHERE ctid IN (
                SELECT ctid FROM identity_attempts WHERE expires<={now} LIMIT {BatchSize});
            DELETE FROM identity_app_attempts WHERE ctid IN (
                SELECT ctid FROM identity_app_attempts WHERE expires<={now} LIMIT {BatchSize});
            DELETE FROM identity_tombstones WHERE ctid IN (
                SELECT ctid FROM identity_tombstones WHERE retain_until<={now} LIMIT {BatchSize});
            DELETE FROM identity_event_inbox WHERE ctid IN (
                SELECT ctid FROM identity_event_inbox WHERE applied<{cutoff} LIMIT {BatchSize});
            DELETE FROM identity_logout_inbox WHERE ctid IN (
                SELECT ctid FROM identity_logout_inbox WHERE received<{cutoff} LIMIT {BatchSize});
            """, ct);
    }

    private async Task MeasureAsync(CancellationToken ct)
    {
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
