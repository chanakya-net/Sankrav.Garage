using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Infrastructure.Persistence;

namespace Sankrav.Garage.Infrastructure.RateLimiting;

public sealed partial class PostgresRateLimitStore(
    NpgsqlDataSource dataSource,
    DatabaseLockTimeouts lockTimeouts,
    ILogger<PostgresRateLimitStore> logger) : IAtomicRateLimitStore
{
    private const string ReadSql = """
        SELECT b.policy_id, b.bucket_key, b.window_start, b.window_seconds, b.count, b.blocked_until
        FROM rate_limit_buckets b
        JOIN unnest(@policies, @keys) AS req(policy_id, bucket_key)
          ON b.policy_id = req.policy_id AND b.bucket_key = req.bucket_key
        """;

    private const string UpsertSql = """
        INSERT INTO rate_limit_buckets (policy_id, bucket_key, window_start, window_seconds, count, blocked_until, expires_at)
        VALUES (@policy_id, @bucket_key, @now, @window_seconds, 0, NULL, @expires_at)
        ON CONFLICT (policy_id, bucket_key) DO UPDATE SET
            window_start = CASE
                WHEN rate_limit_buckets.blocked_until IS NOT NULL AND rate_limit_buckets.blocked_until > @now
                    THEN rate_limit_buckets.window_start
                WHEN rate_limit_buckets.window_start + make_interval(secs => rate_limit_buckets.window_seconds) <= @now
                    THEN @now
                ELSE rate_limit_buckets.window_start
            END,
            window_seconds = @window_seconds,
            count = CASE
                WHEN rate_limit_buckets.blocked_until IS NOT NULL AND rate_limit_buckets.blocked_until > @now
                    THEN rate_limit_buckets.count
                WHEN rate_limit_buckets.window_start + make_interval(secs => rate_limit_buckets.window_seconds) <= @now
                    THEN 0
                ELSE rate_limit_buckets.count
            END,
            blocked_until = CASE
                WHEN rate_limit_buckets.blocked_until IS NOT NULL AND rate_limit_buckets.blocked_until <= @now
                    THEN NULL
                ELSE rate_limit_buckets.blocked_until
            END,
            expires_at = GREATEST(rate_limit_buckets.expires_at, @expires_at)
        RETURNING window_start, count, blocked_until
        """;

    private const string IncrementSql = """
        UPDATE rate_limit_buckets
        SET count = count + 1,
            expires_at = GREATEST(expires_at, @expires_at)
        WHERE policy_id = @policy_id AND bucket_key = @bucket_key
        """;

    private const string BlockSql = """
        UPDATE rate_limit_buckets
        SET blocked_until = @blocked_until,
            expires_at = GREATEST(expires_at, @blocked_until)
        WHERE policy_id = @policy_id AND bucket_key = @bucket_key
        """;

    private const string DeleteExpiredSql = """
        DELETE FROM rate_limit_buckets
        WHERE (policy_id, bucket_key) IN (
            SELECT policy_id, bucket_key
            FROM rate_limit_buckets
            WHERE expires_at <= @now
            ORDER BY expires_at
            LIMIT @batch_size
            FOR UPDATE SKIP LOCKED
        )
        AND expires_at <= @now
        """;

    public async Task<RateLimitResult> AcquireAsync(
        IReadOnlyList<RateBudget> budgets,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(budgets);
        if (budgets.Count == 0)
        {
            return new RateLimitResult(true, int.MaxValue, int.MaxValue, 0);
        }

        var ordered = OrderDistinctBudgets(budgets);
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            var fastRefusal = await TryFastRefuseAsync(connection, ordered, now, cancellationToken);
            if (fastRefusal is not null)
            {
                return fastRefusal;
            }

            return await AcquireTransactionalAsync(connection, ordered, now, cancellationToken);
        }
        catch (DbException ex)
        {
            LogStoreUnavailable(logger, ex.SqlState ?? "unknown");
            throw new RateLimitStoreUnavailableException("Rate-limit store is unavailable.", ex);
        }
    }

    public async Task<int> DeleteExpiredAsync(
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(DeleteExpiredSql, connection);
        cmd.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now);
        cmd.Parameters.AddWithValue("batch_size", NpgsqlDbType.Integer, Math.Max(1, batchSize));
        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static List<RateBudget> OrderDistinctBudgets(IReadOnlyList<RateBudget> budgets) =>
        budgets
            .GroupBy(b => (b.PolicyId, b.BucketKey))
            .Select(g => g.OrderBy(b => b.Limit).First())
            .OrderBy(b => b.PolicyId, StringComparer.Ordinal)
            .ThenBy(b => b.BucketKey, StringComparer.Ordinal)
            .ToList();

    private static async Task<RateLimitResult?> TryFastRefuseAsync(
        NpgsqlConnection connection,
        IReadOnlyList<RateBudget> budgets,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var policies = budgets.Select(b => b.PolicyId).ToArray();
        var keys = budgets.Select(b => b.BucketKey).ToArray();

        await using var cmd = new NpgsqlCommand(ReadSql, connection);
        cmd.Parameters.AddWithValue("policies", NpgsqlDbType.Array | NpgsqlDbType.Text, policies);
        cmd.Parameters.AddWithValue("keys", NpgsqlDbType.Array | NpgsqlDbType.Text, keys);

        var budgetMap = budgets.ToDictionary(b => (b.PolicyId, b.BucketKey));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var budget = budgetMap[(reader.GetString(0), reader.GetString(1))];
            var windowStart = reader.GetFieldValue<DateTimeOffset>(2);
            var windowSeconds = reader.GetInt32(3);
            var count = reader.GetInt32(4);
            var blockedUntil = reader.IsDBNull(5) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(5);

            var refusal = EvaluateFastRefusal(budget, windowStart, windowSeconds, count, blockedUntil, now);
            if (refusal is not null)
            {
                return refusal;
            }
        }

        return null;
    }

    private static RateLimitResult? EvaluateFastRefusal(
        RateBudget budget,
        DateTimeOffset windowStart,
        int windowSeconds,
        int count,
        DateTimeOffset? blockedUntil,
        DateTimeOffset now)
    {
        if (blockedUntil is { } until && until > now)
        {
            var retry = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
            return new RateLimitResult(false, budget.Limit, 0, retry);
        }

        var windowEnd = windowStart.AddSeconds(windowSeconds);
        if (windowEnd > now && count >= budget.Limit && budget.BackoffSeconds == 0)
        {
            var retry = Math.Max(1, (int)Math.Ceiling((windowEnd - now).TotalSeconds));
            return new RateLimitResult(false, budget.Limit, 0, retry);
        }

        return null;
    }

    private async Task<RateLimitResult> AcquireTransactionalAsync(
        NpgsqlConnection connection,
        IReadOnlyList<RateBudget> budgets,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await ConfigureTransactionAsync(connection, tx, cancellationToken);

        var states = await UpsertAndLockBucketsAsync(connection, tx, budgets, now, cancellationToken);
        var (allowed, result, backoffTargets) = EvaluateStates(budgets, states, now);

        if (allowed)
        {
            await IncrementAllAsync(connection, tx, budgets, now, cancellationToken);
        }
        else if (backoffTargets.Count > 0)
        {
            await ApplyBackoffAsync(connection, tx, backoffTargets, now, cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return result;
    }

    private async Task ConfigureTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT set_config('lock_timeout', @timeout, true), set_config('synchronous_commit', 'off', true)",
            connection,
            tx);
        cmd.Parameters.AddWithValue("timeout", NpgsqlDbType.Text, lockTimeouts.FormatValue(LockWait.Brief));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<List<BucketState>> UpsertAndLockBucketsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        IReadOnlyList<RateBudget> budgets,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var states = new List<BucketState>(budgets.Count);
        foreach (var budget in budgets)
        {
            await using var cmd = new NpgsqlCommand(UpsertSql, connection, tx);
            cmd.Parameters.AddWithValue("policy_id", NpgsqlDbType.Text, budget.PolicyId);
            cmd.Parameters.AddWithValue("bucket_key", NpgsqlDbType.Text, budget.BucketKey);
            cmd.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now);
            cmd.Parameters.AddWithValue("window_seconds", NpgsqlDbType.Integer, budget.WindowSeconds);
            cmd.Parameters.AddWithValue("expires_at", NpgsqlDbType.TimestampTz, now.AddSeconds(budget.WindowSeconds));

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            var blocked = reader.IsDBNull(2) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(2);
            states.Add(new BucketState(reader.GetFieldValue<DateTimeOffset>(0), reader.GetInt32(1), blocked));
        }

        return states;
    }

    private static (bool Allowed, RateLimitResult Result, List<RateBudget> BackoffTargets) EvaluateStates(
        IReadOnlyList<RateBudget> budgets,
        IReadOnlyList<BucketState> states,
        DateTimeOffset now)
    {
        var backoffTargets = new List<RateBudget>();
        var minLimit = int.MaxValue;
        var minRemaining = int.MaxValue;
        var maxRetry = 0;
        var refused = false;

        for (var i = 0; i < budgets.Count; i++)
        {
            var budget = budgets[i];
            var state = states[i];

            if (state.BlockedUntil is { } until && until > now)
            {
                refused = true;
                maxRetry = Math.Max(maxRetry, Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds)));
                minLimit = Math.Min(minLimit, budget.Limit);
                continue;
            }

            if (state.Count >= budget.Limit)
            {
                refused = true;
                minLimit = Math.Min(minLimit, budget.Limit);
                var windowRetry = Math.Max(1, (int)Math.Ceiling((state.WindowStart.AddSeconds(budget.WindowSeconds) - now).TotalSeconds));
                var retry = budget.BackoffSeconds > 0 ? Math.Max(windowRetry, budget.BackoffSeconds) : windowRetry;
                maxRetry = Math.Max(maxRetry, retry);
                if (budget.BackoffSeconds > 0)
                {
                    backoffTargets.Add(budget);
                }

                continue;
            }

            var remainingAfter = Math.Max(0, budget.Limit - state.Count - 1);
            if (remainingAfter < minRemaining)
            {
                minRemaining = remainingAfter;
                minLimit = budget.Limit;
            }
        }

        var result = refused
            ? new RateLimitResult(false, minLimit, 0, Math.Max(1, maxRetry))
            : new RateLimitResult(true, minLimit, minRemaining, 0);

        return (!refused, result, backoffTargets);
    }

    private static async Task IncrementAllAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        IReadOnlyList<RateBudget> budgets,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var batch = new NpgsqlBatch(connection, tx);
        foreach (var budget in budgets)
        {
            var cmd = new NpgsqlBatchCommand(IncrementSql);
            cmd.Parameters.AddWithValue("policy_id", NpgsqlDbType.Text, budget.PolicyId);
            cmd.Parameters.AddWithValue("bucket_key", NpgsqlDbType.Text, budget.BucketKey);
            cmd.Parameters.AddWithValue("expires_at", NpgsqlDbType.TimestampTz, now.AddSeconds(budget.WindowSeconds));
            batch.BatchCommands.Add(cmd);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ApplyBackoffAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        IReadOnlyList<RateBudget> backoffTargets,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var batch = new NpgsqlBatch(connection, tx);
        foreach (var budget in backoffTargets)
        {
            var cmd = new NpgsqlBatchCommand(BlockSql);
            cmd.Parameters.AddWithValue("policy_id", NpgsqlDbType.Text, budget.PolicyId);
            cmd.Parameters.AddWithValue("bucket_key", NpgsqlDbType.Text, budget.BucketKey);
            cmd.Parameters.AddWithValue("blocked_until", NpgsqlDbType.TimestampTz, now.AddSeconds(budget.BackoffSeconds));
            batch.BatchCommands.Add(cmd);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rate-limit store failed with SQLSTATE {SqlState}.")]
    private static partial void LogStoreUnavailable(ILogger logger, string sqlState);

    private sealed record BucketState(DateTimeOffset WindowStart, int Count, DateTimeOffset? BlockedUntil);
}
