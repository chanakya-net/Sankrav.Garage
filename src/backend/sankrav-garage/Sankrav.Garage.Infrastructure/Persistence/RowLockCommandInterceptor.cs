using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Sankrav.Garage.Infrastructure.Persistence;

public static class RowLockSqlTags
{
    public const string ForUpdate = "sankrav-garage:lock:for-update";
    public const string ForNoKeyUpdate = "sankrav-garage:lock:for-no-key-update";
    public const string ForShare = "sankrav-garage:lock:for-share";
    public const string ForUpdateSkipLocked = "sankrav-garage:lock:for-update-skip-locked";

    public static bool TryGetClause(string tag, out string clause)
    {
        clause = tag switch
        {
            ForUpdate => "FOR UPDATE",
            ForNoKeyUpdate => "FOR NO KEY UPDATE",
            ForShare => "FOR SHARE",
            ForUpdateSkipLocked => "FOR UPDATE SKIP LOCKED",
            _ => string.Empty,
        };
        return clause.Length > 0;
    }
}

public static class RowLockQueryableExtensions
{
    public static IQueryable<T> ForUpdate<T>(this IQueryable<T> query) where T : class =>
        query.TagWith(RowLockSqlTags.ForUpdate);

    public static IQueryable<T> ForNoKeyUpdate<T>(this IQueryable<T> query) where T : class =>
        query.TagWith(RowLockSqlTags.ForNoKeyUpdate);

    public static IQueryable<T> ForShare<T>(this IQueryable<T> query) where T : class =>
        query.TagWith(RowLockSqlTags.ForShare);

    public static IQueryable<T> ForUpdateSkipLocked<T>(this IQueryable<T> query) where T : class =>
        query.TagWith(RowLockSqlTags.ForUpdateSkipLocked);

    public static async Task<T?> LockSingleOrDefaultAsync<T>(
        this IQueryable<T> query,
        DbContext dbContext,
        CancellationToken cancellationToken)
        where T : class
    {
        PostgresSessionSettings.EnsureOpenTransaction(dbContext);
        var trackedBefore = SnapshotTracked<T>(dbContext);
        var entity = await query.AsTracking().SingleOrDefaultAsync(cancellationToken);
        if (entity is not null && trackedBefore.Contains(entity))
        {
            await dbContext.Entry(entity).ReloadAsync(cancellationToken);
        }

        return entity;
    }

    public static async Task<List<T>> LockListAsync<T>(
        this IQueryable<T> query,
        DbContext dbContext,
        CancellationToken cancellationToken)
        where T : class
    {
        PostgresSessionSettings.EnsureOpenTransaction(dbContext);
        var trackedBefore = SnapshotTracked<T>(dbContext);
        var rows = await query.AsTracking().ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            if (trackedBefore.Contains(row))
            {
                await dbContext.Entry(row).ReloadAsync(cancellationToken);
            }
        }

        return rows;
    }

    private static HashSet<T> SnapshotTracked<T>(DbContext dbContext) where T : class =>
        new(dbContext.ChangeTracker.Entries<T>().Select(entry => entry.Entity), ReferenceEqualityComparer.Instance);
}

public sealed class RowLockCommandInterceptor : DbCommandInterceptor, IQueryExpressionInterceptor
{
    public static RowLockCommandInterceptor Instance { get; } = new();

    private static readonly HashSet<string> AllowedQueryMethods =
    [
        "Where", "Select", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending",
        "Take", "Skip", "First", "FirstOrDefault", "Single", "SingleOrDefault",
        "TagWith", "AsTracking", "AsNoTracking", "AsNoTrackingWithIdentityResolution",
    ];

    private RowLockCommandInterceptor()
    {
    }

    public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
    {
        var finder = new LockTagExpressionValidator();
        finder.Validate(queryExpression);
        return queryExpression;
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ApplyLock(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ApplyLock(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ApplyLock(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ApplyLock(command);
        return ValueTask.FromResult(result);
    }

    private static void ApplyLock(DbCommand command)
    {
        var sql = command.CommandText;
        if (string.IsNullOrEmpty(sql) || !sql.Contains("sankrav-garage:lock:", StringComparison.Ordinal))
        {
            return;
        }

        var (clause, bodyStart) = ParseLeadingLockTag(sql);
        var body = sql.AsSpan(bodyStart).TrimStart();

        if (body.Contains("sankrav-garage:lock:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Row-lock SQL tag appeared after executable SQL. Register RowLockCommandInterceptor.Instance first.");
        }

        if (clause is null)
        {
            throw new InvalidOperationException("Unrecognized or misplaced row-lock SQL tag.");
        }

        if (command.Transaction is null)
        {
            throw new InvalidOperationException($"Row lock '{clause}' requires an active explicit transaction.");
        }

        if (!body.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Row lock '{clause}' can only be applied to SELECT statements.");
        }

        var trimmed = sql.TrimEnd();
        if (trimmed.EndsWith(clause, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        command.CommandText = trimmed.EndsWith(';')
            ? $"{trimmed[..^1]}\n{clause};"
            : $"{trimmed}\n{clause}";
    }

    private static (string? Clause, int BodyStart) ParseLeadingLockTag(string sql)
    {
        string? clause = null;
        var index = 0;
        while (index < sql.Length)
        {
            while (index < sql.Length && char.IsWhiteSpace(sql[index]))
            {
                index++;
            }

            if (index + 1 >= sql.Length || sql[index] != '-' || sql[index + 1] != '-')
            {
                break;
            }

            var lineEnd = sql.IndexOf('\n', index);
            var comment = (lineEnd < 0 ? sql[(index + 2)..] : sql[(index + 2)..lineEnd]).Trim();
            if (RowLockSqlTags.TryGetClause(comment, out var matched))
            {
                if (clause is not null && !string.Equals(clause, matched, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Conflicting row-lock tags were applied to the same query.");
                }

                clause = matched;
            }

            index = lineEnd < 0 ? sql.Length : lineEnd + 1;
        }

        return (clause, index);
    }

    private sealed class LockTagExpressionValidator : ExpressionVisitor
    {
        private bool _hasLockTag;
        private readonly List<string> _disallowedOperators = [];

        public void Validate(Expression expression)
        {
            Visit(expression);
            if (_hasLockTag && _disallowedOperators.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Row-lock queries cannot use unsupported operators: {string.Join(", ", _disallowedOperators)}.");
            }
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.Name == "TagWith" && node.Arguments.Count >= 2 && node.Arguments[1] is ConstantExpression { Value: string tag }
                && RowLockSqlTags.TryGetClause(tag, out _))
            {
                _hasLockTag = true;
            }
            else if (!AllowedQueryMethods.Contains(node.Method.Name) && node.Method.DeclaringType == typeof(Queryable))
            {
                _disallowedOperators.Add(node.Method.Name);
            }

            return base.VisitMethodCall(node);
        }
    }
}
