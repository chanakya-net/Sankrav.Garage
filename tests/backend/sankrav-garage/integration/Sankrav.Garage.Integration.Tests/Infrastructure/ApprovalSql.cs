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

    public static async Task<long> CountAsync(ClonedGarageDatabase db, string sql)
    {
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, migrator);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
