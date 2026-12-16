using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class TenantPolicyAndSchemaTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task TenantPolicyManifest_MatchesLiveCatalogAndEnforcesForceRls()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var options = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(db.MigratorConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using var context = new GarageDbContext(options);
        var modelTables = context.Model.GetEntityTypes()
            .Select(e => e.GetTableName())
            .Where(name => !string.IsNullOrEmpty(name))
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        var manifestTables = TenantPolicyManifest.Entries
            .Select(e => e.TableName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(modelTables, manifestTables);

        await using var conn = new NpgsqlConnection(db.MigratorConnectionString);
        await conn.OpenAsync();

        foreach (var entry in TenantPolicyManifest.Entries)
        {
            var (rlsEnabled, rlsForced) = await ReadRlsFlagsAsync(conn, entry.TableName);
            var policies = await ReadPoliciesAsync(conn, entry.TableName);

            if (!entry.RequiresRls)
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.ExemptionReason));
                Assert.False(rlsEnabled);
                Assert.Empty(policies);
                continue;
            }

            Assert.True(rlsEnabled, $"Expected RLS enabled on {entry.TableName}");
            Assert.True(rlsForced, $"Expected FORCE RLS on {entry.TableName}");
            var policy = Assert.Single(policies);
            Assert.Equal(entry.PolicyName, policy.PolicyName);
            Assert.False(string.IsNullOrWhiteSpace(policy.Qual));
            Assert.False(string.IsNullOrWhiteSpace(policy.WithCheck));
            Assert.Contains("nullif", policy.Qual, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(entry.PredicateColumn!, policy.Qual, StringComparison.OrdinalIgnoreCase);
            Assert.True(
                await HasLeadingIndexAsync(conn, entry.TableName, entry.RequiredIndexColumn!),
                $"Missing leading index on {entry.TableName}.{entry.RequiredIndexColumn}");
        }
    }

    [Fact]
    public async Task SqlLogicPolicy_HasZeroUserDefinedTriggersOrFunctions()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var conn = new NpgsqlConnection(db.MigratorConnectionString);
        await conn.OpenAsync();

        await using var triggerCmd = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND NOT t.tgisinternal
            """,
            conn);
        Assert.Equal(0L, (long)(await triggerCmd.ExecuteScalarAsync())!);

        await using var funcCmd = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'public'
              AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.deptype = 'e')
            """,
            conn);
        Assert.Equal(0L, (long)(await funcCmd.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task RestrictedRuntimeRole_EnforcesWorkshopRlsIsolationAndBlocksDdl()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var workshopA = Guid.NewGuid();
        var workshopB = Guid.NewGuid();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var memberA = Guid.NewGuid();
        var memberB = Guid.NewGuid();

        await using (var migrator = new NpgsqlConnection(db.MigratorConnectionString))
        {
            await migrator.OpenAsync();
            await ExecAsync(
                migrator,
                $"""
                INSERT INTO staff_users (
                    id, display_name, email, email_normalized, email_verified, phone_verified,
                    password_hash, security_version, is_active, created_at, updated_at)
                VALUES
                    ('{userA}', 'Owner A', 'a@g.in', 'a@g.in', true, false, 'h', 1, true, now(), now()),
                    ('{userB}', 'Owner B', 'b@g.in', 'b@g.in', true, false, 'h', 1, true, now(), now());
                """);

            await SeedWorkshopAsync(migrator, workshopA, userA, memberA, "Workshop A");
            await SeedWorkshopAsync(migrator, workshopB, userB, memberB, "Workshop B");
        }

        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();

        // 1. Runtime role cannot alter schema (DDL refused)
        var ddlEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecAsync(runtime, "CREATE TABLE forbidden_runtime_table (id int);"));
        Assert.Equal("42501", ddlEx.SqlState);

        // 2. Uninitialized context sees 0 rows (fail-closed)
        await using (var tx = await runtime.BeginTransactionAsync())
        {
            Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM workshops"));
            Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM workshop_members"));
            await tx.RollbackAsync();
        }

        // 3. Scoped to Workshop A: sees only A, cannot see or insert into B
        await using (var tx = await runtime.BeginTransactionAsync())
        {
            await ExecAsync(runtime, $"SELECT set_config('app.workshop_id', '{workshopA}', true);", tx);
            Assert.Equal(1L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM workshops"));
            Assert.Equal(0L, await ScalarLongAsync(runtime, tx, $"SELECT count(*) FROM workshops WHERE id = '{workshopB}'"));
            var otherMembersSql = $"SELECT count(*) FROM workshop_members WHERE workshop_id = '{workshopB}'";
            Assert.Equal(0L, await ScalarLongAsync(runtime, tx, otherMembersSql));

            var writeEx = await Assert.ThrowsAsync<PostgresException>(() =>
                ExecAsync(
                    runtime,
                    $"""
                    INSERT INTO workshop_members (id, workshop_id, staff_user_id, role, status, created_at, updated_at)
                    VALUES ('{Guid.NewGuid()}', '{workshopB}', '{userA}', 'Owner', 'Active', now(), now());
                    """,
                    tx));
            Assert.Equal("42501", writeEx.SqlState);
            await tx.RollbackAsync();
        }
    }

    [Fact]
    public async Task RuntimeRoleGuard_RefusesSuperuserStartup()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, useMigratorRole: true, requireRestrictedRuntimeRole: true);

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    private static async Task SeedWorkshopAsync(
        NpgsqlConnection conn,
        Guid workshopId,
        Guid userId,
        Guid memberId,
        string name)
    {
        await using var tx = await conn.BeginTransactionAsync();
        await ExecAsync(conn, $"SELECT set_config('app.workshop_id', '{workshopId}', true);", tx);
        await ExecAsync(
            conn,
            $"""
            INSERT INTO workshops (id, name, phone, address, time_zone, document_language, created_at, updated_at)
            VALUES ('{workshopId}', '{name}', '9999999999', 'Addr', 'Asia/Kolkata', 'en-IN', now(), now());
            INSERT INTO workshop_members (id, workshop_id, staff_user_id, role, status, created_at, updated_at)
            VALUES ('{memberId}', '{workshopId}', '{userId}', 'Owner', 'Active', now(), now());
            """,
            tx);
        await tx.CommitAsync();
    }

    private static async Task<(bool Enabled, bool Forced)> ReadRlsFlagsAsync(NpgsqlConnection conn, string tableName)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT c.relrowsecurity, c.relforcerowsecurity
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relname = @table
            """,
            conn);
        cmd.Parameters.AddWithValue("table", tableName);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetBoolean(0), reader.GetBoolean(1));
    }

    private static async Task<List<(string PolicyName, string Qual, string WithCheck)>> ReadPoliciesAsync(
        NpgsqlConnection conn,
        string tableName)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT polname,
                   coalesce(pg_get_expr(polqual, polrelid), ''),
                   coalesce(pg_get_expr(polwithcheck, polrelid), '')
            FROM pg_policy p
            JOIN pg_class c ON c.oid = p.polrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relname = @table
            """,
            conn);
        cmd.Parameters.AddWithValue("table", tableName);
        var list = new List<(string, string, string)>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return list;
    }

    private static async Task<bool> HasLeadingIndexAsync(NpgsqlConnection conn, string tableName, string columnName)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*) > 0
            FROM pg_index i
            JOIN pg_class t ON t.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = i.indkey[0]
            WHERE n.nspname = 'public' AND t.relname = @table AND a.attname = @col
            """,
            conn);
        cmd.Parameters.AddWithValue("table", tableName);
        cmd.Parameters.AddWithValue("col", columnName);
        return (bool)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql, NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
