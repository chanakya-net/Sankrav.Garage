using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Sankrav.Garage.Infrastructure.Persistence;

public enum LockWait
{
    Brief = 1,
    Standard = 2,
}

public sealed class DatabaseLockOptions
{
    public const string SectionName = "DatabaseLocks";

    public TimeSpan Brief { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan Standard { get; init; } = TimeSpan.FromSeconds(5);

    public IEnumerable<ValidationResult> Validate()
    {
        var min = TimeSpan.FromMilliseconds(1);
        var max = TimeSpan.FromMinutes(1);
        if (Brief < min || Brief > max)
        {
            yield return new ValidationResult("DatabaseLocks:Brief must be between 1ms and 1min.", [nameof(Brief)]);
        }

        if (Standard < min || Standard > max)
        {
            yield return new ValidationResult("DatabaseLocks:Standard must be between 1ms and 1min.", [nameof(Standard)]);
        }
    }
}

public sealed class DatabaseLockTimeouts(IOptions<DatabaseLockOptions> options)
{
    private readonly DatabaseLockOptions _options = options.Value;

    public string FormatValue(LockWait wait)
    {
        var duration = wait == LockWait.Brief ? _options.Brief : _options.Standard;
        var ms = Math.Max(1, (long)Math.Round(duration.TotalMilliseconds));
        return string.Create(CultureInfo.InvariantCulture, $"{ms}ms");
    }

    public Task SetLockTimeoutAsync(DbContext dbContext, LockWait wait, CancellationToken cancellationToken) =>
        dbContext.SetLocalConfigAsync("lock_timeout", FormatValue(wait), cancellationToken);

    public static async Task<string> ReadLockTimeoutAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        PostgresSessionSettings.EnsureOpenTransaction(dbContext);
        var rows = await dbContext.Database
            .SqlQueryRaw<string>("SELECT current_setting('lock_timeout') AS \"Value\"")
            .ToListAsync(cancellationToken);
        return rows.Count > 0 ? rows[0] : "0";
    }

    public async Task<IAsyncDisposable> EnterLockBudgetAsync(
        DbContext dbContext,
        LockWait wait,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        var previous = await ReadLockTimeoutAsync(dbContext, cancellationToken);
        await SetLockTimeoutAsync(dbContext, wait, cancellationToken);
        return new LockBudgetScope(dbContext, previous);
    }

    private sealed class LockBudgetScope(DbContext dbContext, string previousValue) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (dbContext.Database.CurrentTransaction is null)
            {
                return;
            }

            try
            {
                await dbContext.SetLocalConfigAsync("lock_timeout", previousValue, CancellationToken.None);
            }
            catch (DbException ex) when (PersistenceFailures.IsAbortedTransaction(ex))
            {
                // Transaction already aborted; PostgreSQL discards transaction-local settings on rollback.
            }
        }
    }
}
