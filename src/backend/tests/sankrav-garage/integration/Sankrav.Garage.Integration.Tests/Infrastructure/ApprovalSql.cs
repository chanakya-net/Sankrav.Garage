using Npgsql;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

/// <summary>Direct SQL as the migrator role, for setting up states the API cannot reach (a stalled email worker).</summary>
internal static class ApprovalSql
{
    public static async Task ExecAsync(ClonedGarageDatabase db, string sql)
    {
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, migrator);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Does the work while another connection holds what the SQL locks.</summary>
    public static async Task WhileLockedAsync(ClonedGarageDatabase db, string sql, Func<Task> work)
    {
        await using var other = new NpgsqlConnection(db.MigratorConnectionString);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand(sql, other, tx);
        if (await cmd.ExecuteScalarAsync() is null)
        {
            throw new InvalidOperationException("Nothing was locked.");
        }

        await work();
    }

    public static async Task<long> CountAsync(ClonedGarageDatabase db, string sql)
    {
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, migrator);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
