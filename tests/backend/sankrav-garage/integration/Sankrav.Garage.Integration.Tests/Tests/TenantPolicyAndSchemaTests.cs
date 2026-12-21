using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class TenantPolicyAndSchemaTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task TenantPolicyManifest_MatchesLivePostgresCatalogAndEnforcesForceRls()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var conn = new NpgsqlConnection(db.MigratorConnectionString);
        await conn.OpenAsync();

        var liveTables = await ReadLivePublicTablesAsync(conn);
        var manifestTables = TenantPolicyManifest.Entries
            .Select(e => e.TableName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(liveTables, manifestTables);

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

            var expectedNames = entry.PolicyNames!.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            var actualNames = policies.Select(p => p.PolicyName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(expectedNames, actualNames);

            foreach (var policy in policies)
            {
                var combined = $"{policy.Qual} {policy.WithCheck}";
                Assert.Contains("nullif", combined, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(entry.PredicateColumn!, combined, StringComparison.OrdinalIgnoreCase);
            }

            Assert.True(
                await HasLeadingIndexAsync(conn, entry.TableName, entry.RequiredIndexColumn!),
                $"Missing leading index on {entry.TableName}.{entry.RequiredIndexColumn}");
        }
    }

    [Theory]
    [InlineData("estimate_lines")]
    [InlineData("approvals")]
    [InlineData("approval_lines")]
    [InlineData("work_entries")]
    [InlineData("customer_changes")]
    public async Task FrozenWorkRecords_RuntimeRoleCannotUpdateOrDelete(string table)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();

        // Privileges are checked before any row is looked at, so the refusal does not depend on data.
        foreach (var sql in new[] { $"UPDATE {table} SET workshop_id = workshop_id", $"DELETE FROM {table}" })
        {
            await using var tx = await runtime.BeginTransactionAsync();
            await ExecAsync(runtime, $"SELECT set_config('app.workshop_id', '{Guid.NewGuid()}', true);", tx);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(runtime, sql, tx));
            Assert.Equal("42501", refused.SqlState);
            await tx.RollbackAsync();
        }

        // The table policies alone also refuse changes: only SELECT and INSERT policies exist.
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        var commands = await ReadPolicyCommandsAsync(migrator, table);
        Assert.Equal(["a", "r"], commands);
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
    public async Task RestrictedRuntimeRole_EnforcesFullCrudRlsAcrossAllFourTablesAndBlocksDdl()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var ids = await SeedTwoWorkshopsFullDataAsync(db.MigratorConnectionString);

        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();

        var ddlEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecAsync(runtime, "CREATE TABLE forbidden_runtime_table (id int);"));
        Assert.Equal("42501", ddlEx.SqlState);

        await AssertFailClosedReadsAsync(runtime);
        await AssertCrossWorkshopCrudBlockedAsync(runtime, ids);
        await AssertSessionInsertWithoutWorkshopScopeBlockedAsync(runtime, ids);
    }

    [Fact]
    public async Task RuntimeRoleGuard_RefusesSuperuserAndNonSuperuserWithDdlRights()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using (var superFactory = new GarageApiFactory(db, useMigratorRole: true, requireRestrictedRuntimeRole: true))
        {
            AssertStartupRefusedByRoleGuard(superFactory);
        }

        // Grant schema CREATE to the non-superuser runtime role and verify RuntimeRoleGuard refuses startup.
        await using (var migrator = new NpgsqlConnection(db.MigratorConnectionString))
        {
            await migrator.OpenAsync();
            await ExecAsync(migrator, "GRANT CREATE ON SCHEMA public TO garage_app;");
        }

        await using var ddlFactory = new GarageApiFactory(db, useMigratorRole: false, requireRestrictedRuntimeRole: true);
        AssertStartupRefusedByRoleGuard(ddlFactory);
    }

    /// <summary>
    /// The guard's InvalidOperationException fails host startup. WebApplicationFactory usually rethrows it, but when the
    /// failed app tears its host down first, its deferred host surfaces an ObjectDisposedException instead (a race in
    /// the test host, seen under CPU load). Either way startup must fail, and the logged cause must be the guard's.
    /// </summary>
    private static void AssertStartupRefusedByRoleGuard(GarageApiFactory factory)
    {
        var thrown = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.True(thrown is InvalidOperationException or ObjectDisposedException, thrown.GetType().FullName);
        Assert.Contains(factory.LogSink.Events, e =>
            e.MessageTemplate.Text == "Hosting failed to start"
            && e.Properties.TryGetValue("ExceptionTypes", out var types)
            && types.ToString().Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
    }

    private static async Task AssertFailClosedReadsAsync(NpgsqlConnection runtime)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM workshops"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM workshop_members"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM staff_invitations"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM staff_sessions"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM workshop_document_settings"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM document_versions"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM document_photos"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM document_links"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM document_view_sessions"));
        foreach (var table in Stage5Tables)
        {
            Assert.Equal(0L, await ScalarLongAsync(runtime, tx, $"SELECT count(*) FROM {table}"));
        }

        await tx.RollbackAsync();
    }

    /// <summary>The ten workshop-scoped tables Stage 5 added.</summary>
    internal static readonly string[] Stage5Tables =
    [
        "job_lines",
        "favourites",
        "estimate_lines",
        "approval_requests",
        "approval_view_sessions",
        "approvals",
        "approval_lines",
        "work_entries",
        "staff_alerts",
        "customer_changes",
    ];

    /// <summary>Stage 5 tables whose rows the app may change or remove (the rest are insert-only).</summary>
    internal static readonly string[] Stage5MutableTables =
        ["job_lines", "favourites", "approval_requests", "approval_view_sessions", "staff_alerts"];

    /// <summary>
    /// Scoped to one workshop, the runtime role sees none of another workshop's Stage 5 rows and changes none of them.
    /// Used with seeded rows here and with rows made through the API in the cross-workshop HTTP test.
    /// </summary>
    internal static async Task AssertStage5RowsHiddenAsync(NpgsqlConnection runtime, NpgsqlTransaction tx, Guid otherWorkshop)
    {
        foreach (var table in Stage5Tables)
        {
            var other = $"SELECT count(*) FROM {table} WHERE workshop_id = '{otherWorkshop}'";
            Assert.True(0L == await ScalarLongAsync(runtime, tx, other), $"{table} shows another workshop's rows");
        }

        foreach (var table in Stage5MutableTables)
        {
            var update = $"UPDATE {table} SET workshop_id = workshop_id WHERE workshop_id = '{otherWorkshop}'";
            Assert.Equal(0, await ExecCountAsync(runtime, update, tx));
            Assert.Equal(0, await ExecCountAsync(runtime, $"DELETE FROM {table} WHERE workshop_id = '{otherWorkshop}'", tx));
        }
    }

    private static async Task AssertCrossWorkshopCrudBlockedAsync(NpgsqlConnection runtime, SeedIds ids)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        await ExecAsync(runtime, $"SELECT set_config('app.workshop_id', '{ids.WorkshopA}', true);", tx);

        Assert.Equal(1L, await ScalarLongAsync(runtime, tx, "SELECT count(*) FROM workshops"));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, $"SELECT count(*) FROM workshops WHERE id = '{ids.WorkshopB}'"));
        var bMembers = $"SELECT count(*) FROM workshop_members WHERE workshop_id = '{ids.WorkshopB}'";
        var bInvites = $"SELECT count(*) FROM staff_invitations WHERE workshop_id = '{ids.WorkshopB}'";
        var bSessions = $"SELECT count(*) FROM staff_sessions WHERE workshop_id = '{ids.WorkshopB}'";
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, bMembers));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, bInvites));
        Assert.Equal(0L, await ScalarLongAsync(runtime, tx, bSessions));

        Assert.Equal(0, await ExecCountAsync(runtime, $"UPDATE workshops SET name = 'Pwn' WHERE id = '{ids.WorkshopB}'", tx));
        var updMember = $"UPDATE workshop_members SET role = 'Mechanic' WHERE workshop_id = '{ids.WorkshopB}'";
        Assert.Equal(0, await ExecCountAsync(runtime, updMember, tx));
        Assert.Equal(0, await ExecCountAsync(runtime, $"DELETE FROM staff_invitations WHERE workshop_id = '{ids.WorkshopB}'", tx));
        Assert.Equal(0, await ExecCountAsync(runtime, $"DELETE FROM staff_sessions WHERE workshop_id = '{ids.WorkshopB}'", tx));

        var insertMember = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecAsync(
                runtime,
                $"INSERT INTO workshop_members (id, workshop_id, staff_user_id, role, status, created_at, updated_at) " +
                $"VALUES ('{Guid.NewGuid()}', '{ids.WorkshopB}', '{ids.UserA}', 'Owner', 'Active', now(), now());",
                tx));
        Assert.Equal("42501", insertMember.SqlState);
        await tx.RollbackAsync();

        // Stage 5: each workshop has a favourite. Workshop A sees its own only, and cannot add one for workshop B.
        await using var stage5 = await runtime.BeginTransactionAsync();
        await ExecAsync(runtime, $"SELECT set_config('app.workshop_id', '{ids.WorkshopA}', true);", stage5);
        Assert.Equal(1L, await ScalarLongAsync(runtime, stage5, "SELECT count(*) FROM favourites"));
        await AssertStage5RowsHiddenAsync(runtime, stage5, ids.WorkshopB);
        var insertFavourite = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecAsync(runtime, FavouriteInsert(ids.WorkshopB, ids.MemberB), stage5));
        Assert.Equal("42501", insertFavourite.SqlState);
        await stage5.RollbackAsync();
    }

    private static string FavouriteInsert(Guid workshopId, Guid memberId) =>
        $"""
        INSERT INTO favourites (
            id, workshop_id, kind, description, unit, unit_price_paise, created_by, created_at, updated_at)
        VALUES ('{Guid.NewGuid()}', '{workshopId}', 'Part', 'Air filter', 'pc', 50000, '{memberId}', now(), now());
        """;

    private static async Task AssertSessionInsertWithoutWorkshopScopeBlockedAsync(NpgsqlConnection runtime, SeedIds ids)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        await ExecAsync(runtime, "SELECT set_config('app.workshop_id', '', true);", tx);
        await ExecAsync(runtime, $"SELECT set_config('app.staff_user_id', '{ids.UserA}', true);", tx);

        var sessionInsertEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecAsync(
                runtime,
                $"""
                INSERT INTO staff_sessions (
                    id, family_id, staff_user_id, workshop_id, security_version, refresh_hash, expires_at, created_at)
                VALUES (
                    '{Guid.NewGuid()}', '{Guid.NewGuid()}', '{ids.UserA}', '{ids.WorkshopB}',
                    1, decode('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'hex'),
                    now() + interval '1 day', now());
                """,
                tx));
        Assert.Equal("42501", sessionInsertEx.SqlState);
        await tx.RollbackAsync();
    }

    private static async Task<SeedIds> SeedTwoWorkshopsFullDataAsync(string migratorConn)
    {
        var ids = new SeedIds(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var migrator = new NpgsqlConnection(migratorConn);
        await migrator.OpenAsync();
        await ExecAsync(
            migrator,
            $"""
            INSERT INTO staff_users (
                id, display_name, email, email_normalized, email_verified, phone_verified,
                security_version, is_active, created_at, updated_at)
            VALUES
                ('{ids.UserA}', 'Owner A', 'a@g.in', 'a@g.in', true, false, 1, true, now(), now()),
                ('{ids.UserB}', 'Owner B', 'b@g.in', 'b@g.in', true, false, 1, true, now(), now());
            """);

        await SeedWorkshopAsync(migrator, ids.WorkshopA, ids.UserA, ids.MemberA, "Workshop A", "11");
        await SeedWorkshopAsync(migrator, ids.WorkshopB, ids.UserB, ids.MemberB, "Workshop B", "22");
        return ids;
    }

    private static async Task SeedWorkshopAsync(
        NpgsqlConnection conn,
        Guid workshopId,
        Guid userId,
        Guid memberId,
        string name,
        string hexByte)
    {
        var hash = string.Concat(Enumerable.Repeat(hexByte, 32));
        await using var tx = await conn.BeginTransactionAsync();
        await ExecAsync(conn, $"SELECT set_config('app.workshop_id', '{workshopId}', true);", tx);
        await ExecAsync(
            conn,
            $"""
            INSERT INTO workshops (id, name, phone, address, time_zone, document_language, created_at, updated_at)
            VALUES ('{workshopId}', '{name}', '9999999999', 'Addr', 'Asia/Kolkata', 'en-IN', now(), now());
            INSERT INTO workshop_members (id, workshop_id, staff_user_id, role, status, created_at, updated_at)
            VALUES ('{memberId}', '{workshopId}', '{userId}', 'Owner', 'Active', now(), now());
            INSERT INTO staff_invitations (
                id, workshop_id, invited_by_member_id, email, email_normalized, role, version, expires_at, created_at)
            VALUES (
                '{Guid.NewGuid()}', '{workshopId}', '{memberId}', 'inv@g.in', 'inv@g.in',
                'Mechanic', 1, now() + interval '7 days', now());
            INSERT INTO identity_links (
                id, staff_user_id, issuer, subject, linked_at, retired, profile_version, contact_version, projected_at)
            VALUES ('{userId}', '{userId}', 'https://accounts.sankrav.test:8443', '{userId}', now(), false, 0, 1, 1);
            INSERT INTO staff_sessions (
                id, family_id, staff_user_id, workshop_id, security_version, refresh_hash, expires_at, created_at, identity_link_id)
            VALUES (
                '{Guid.NewGuid()}', '{Guid.NewGuid()}', '{userId}', '{workshopId}',
                1, decode('{hash}', 'hex'), now() + interval '14 days', now(), '{userId}');
            """,
            tx);
        await ExecAsync(conn, FavouriteInsert(workshopId, memberId), tx);
        await tx.CommitAsync();
    }

    private static async Task<string[]> ReadLivePublicTablesAsync(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT tablename FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename",
            conn);
        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var table = reader.GetString(0);
            if (table != "__EFMigrationsHistory")
            {
                names.Add(table);
            }
        }

        return [.. names];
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

    /// <summary>The commands the table's policies cover: r = SELECT, a = INSERT, w = UPDATE, d = DELETE, * = ALL.</summary>
    private static async Task<string[]> ReadPolicyCommandsAsync(NpgsqlConnection conn, string tableName)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT p.polcmd::text
            FROM pg_policy p
            JOIN pg_class t ON t.oid = p.polrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'public' AND t.relname = @table
            ORDER BY 1
            """,
            conn);
        cmd.Parameters.AddWithValue("table", tableName);
        var list = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(reader.GetString(0));
        }

        return [.. list];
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

    private static async Task<int> ExecCountAsync(NpgsqlConnection conn, string sql, NpgsqlTransaction tx)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        return await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private sealed record SeedIds(
        Guid WorkshopA,
        Guid WorkshopB,
        Guid UserA,
        Guid UserB,
        Guid MemberA,
        Guid MemberB);
}
