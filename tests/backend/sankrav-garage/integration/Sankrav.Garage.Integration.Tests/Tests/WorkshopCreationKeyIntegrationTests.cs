using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// POST /api/workshops with an optional request key: one workshop per (signed-in user, key), a replay answers 200
/// with a newly issued session, changed content is refused, and the key never crosses users.
/// </summary>
[Collection("Garage Integration")]
public sealed class WorkshopCreationKeyIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task SameKeyAndContent_FirstCreates201_ReplayReturnsSameWorkshopWithFreshSession()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var signedIn = await new GarageActors(factory).RegisterAndVerifyAsync("Asha", "asha@keys.in");
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), signedIn.AccessToken);
        var request = Request("Apex Motors", Guid.NewGuid());

        var first = await client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = await GarageActors.ReadAsync<CreateWorkshopResponse>(first);

        // Surrounding spaces are trimmed before the content is compared, as the workshop stores it.
        var retry = request with { Name = "  Apex Motors ", Address = request.Address + " " };
        var second = await client.PostAsJsonAsync("/api/workshops", retry, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var replayed = await GarageActors.ReadAsync<CreateWorkshopResponse>(second);

        Assert.Equal(created.Workshop.Id, replayed.Workshop.Id);
        Assert.Equal(created.Session.ActiveWorkshop!.MemberId, replayed.Session.ActiveWorkshop!.MemberId);
        Assert.Equal(WorkshopRole.Owner, replayed.Session.ActiveWorkshop.Role);
        Assert.NotEqual(created.Session.SessionId, replayed.Session.SessionId);
        Assert.NotEqual(created.Session.RefreshToken, replayed.Session.RefreshToken);

        // Both sessions work; the caller still belongs to exactly one workshop.
        foreach (var session in new[] { created.Session, replayed.Session })
        {
            using var scoped = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken);
            var ws = await scoped.GetAsync($"/api/workshops/{created.Workshop.Id}");
            Assert.Equal(HttpStatusCode.OK, ws.StatusCode);
        }

        Assert.Single(await MembershipsAsync(factory, replayed.Session.AccessToken));
    }

    [Fact]
    public async Task SameKeyWithChangedContent_IsRefused409AndCreatesNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var signedIn = await new GarageActors(factory).RegisterAndVerifyAsync("Asha", "asha@change.in");
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), signedIn.AccessToken);
        var request = Request("Apex Motors", Guid.NewGuid());
        Assert.Equal(
            HttpStatusCode.Created,
            (await client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions)).StatusCode);

        var changed = await client.PostAsJsonAsync(
            "/api/workshops",
            request with { Phone = "+919000000000" },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var body = await changed.Content.ReadAsStringAsync();
        Assert.Equal("Workshop.RequestKeyReused", ReadCode(body));
        Assert.DoesNotContain("Apex", body, StringComparison.Ordinal);
        Assert.Single(await MembershipsAsync(factory, signedIn.AccessToken));
    }

    [Fact]
    public async Task ConcurrentRequestsWithOneKey_MakeExactlyOneWorkshop()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var signedIn = await new GarageActors(factory).RegisterAndVerifyAsync("Asha", "asha@race.in");
        var request = Request("Race Motors", Guid.NewGuid());

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            using var client = GarageApiFactory.WithBearer(factory.CreateClient(), signedIn.AccessToken);
            await gate.Task;
            var resp = await client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions);
            return (resp.StatusCode, Body: await GarageActors.ReadAsync<CreateWorkshopResponse>(resp));
        })).ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(calls);

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK));
        Assert.Single(results.Select(r => r.Body.Workshop.Id).Distinct());
        Assert.Equal(results.Length, results.Select(r => r.Body.Session.SessionId).Distinct().Count());
        Assert.Single(await MembershipsAsync(factory, signedIn.AccessToken));
    }

    [Fact]
    public async Task TwoUsersWithTheSameKey_EachGetTheirOwnWorkshop()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var asha = await actors.RegisterAndVerifyAsync("Asha", "asha@shared-key.in");
        var vikram = await actors.RegisterAndVerifyAsync("Vikram", "vikram@shared-key.in");
        var key = Guid.NewGuid();

        using var ashaClient = GarageApiFactory.WithBearer(factory.CreateClient(), asha.AccessToken);
        using var vikramClient = GarageApiFactory.WithBearer(factory.CreateClient(), vikram.AccessToken);
        var ashaResp = await ashaClient.PostAsJsonAsync("/api/workshops", Request("Apex Motors", key), GarageApiFactory.JsonOptions);
        var vikramResp = await vikramClient.PostAsJsonAsync("/api/workshops", Request("Apex Motors", key), GarageApiFactory.JsonOptions);

        Assert.Equal(HttpStatusCode.Created, ashaResp.StatusCode);
        Assert.Equal(HttpStatusCode.Created, vikramResp.StatusCode);
        var ashaWorkshop = (await GarageActors.ReadAsync<CreateWorkshopResponse>(ashaResp)).Workshop;
        var vikramBody = await vikramResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(ashaWorkshop.Id.ToString(), vikramBody, StringComparison.OrdinalIgnoreCase);

        // Different content under the same key from another user is not a collision either.
        var vikramChanged = await vikramClient.PostAsJsonAsync(
            "/api/workshops",
            Request("Metro Auto", key),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, vikramChanged.StatusCode);
        var ashaReplay = await ashaClient.PostAsJsonAsync("/api/workshops", Request("Apex Motors", key), GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, ashaReplay.StatusCode);
        Assert.Equal(ashaWorkshop.Id, (await GarageActors.ReadAsync<CreateWorkshopResponse>(ashaReplay)).Workshop.Id);
    }

    [Fact]
    public async Task MissingKey_KeepsTheOldBehaviourOfOneWorkshopPerRequest()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var signedIn = await new GarageActors(factory).RegisterAndVerifyAsync("Asha", "asha@nokey.in");
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), signedIn.AccessToken);

        // The web app's body (WorkshopProfileRequest) has no key at all.
        var profile = new WorkshopProfileRequest("Apex Motors", "+919876543210", "12 Main Road, Pune");
        for (var i = 0; i < 2; i++)
        {
            var resp = await client.PostAsJsonAsync("/api/workshops", profile, GarageApiFactory.JsonOptions);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        }

        Assert.Equal(2, (await MembershipsAsync(factory, signedIn.AccessToken)).Count);
    }

    [Fact]
    public async Task ReplayAfterTheCreatorWasRemoved_IsRefusedWithoutDisclosingTheWorkshopOrIssuingASession()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var signedIn = await actors.RegisterAndVerifyAsync("Asha", "asha@removed.in");
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), signedIn.AccessToken);
        var request = Request("Hidden Motors", Guid.NewGuid());
        var created = await GarageActors.ReadAsync<CreateWorkshopResponse>(
            await client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions));

        var asha = new WorkshopActor(
            created.Workshop,
            created.Session,
            GarageApiFactory.WithBearer(factory.CreateClient(), created.Session.AccessToken));
        var partner = await actors.AddStaffAsync(asha, "Vikram", "vikram@removed.in", WorkshopRole.Owner);
        using var partnerClient = partner.Client;
        var roleChange = await partnerClient.PatchAsJsonAsync(
            $"/api/workshops/{created.Workshop.Id}/members/{asha.MemberId}",
            new ChangeMemberRoleRequest(WorkshopRole.Adviser),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, roleChange.StatusCode);
        var afterChange = await client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, afterChange.StatusCode);
        var current = await GarageActors.ReadAsync<CreateWorkshopResponse>(afterChange);
        Assert.Equal(WorkshopRole.Adviser, current.Session.ActiveWorkshop!.Role);

        var removed = await partnerClient.DeleteAsync($"/api/workshops/{created.Workshop.Id}/members/{asha.MemberId}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var sessionsBefore = await CountSessionsAsync(db, signedIn.User.Id, created.Workshop.Id);
        var replay = await client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        var body = await replay.Content.ReadAsStringAsync();
        Assert.Equal("Workshop.RequestKeyReused", ReadCode(body));
        Assert.DoesNotContain("Hidden Motors", body, StringComparison.Ordinal);
        Assert.DoesNotContain(created.Workshop.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sessionsBefore, await CountSessionsAsync(db, signedIn.User.Id, created.Workshop.Id));
        Assert.Empty(await MembershipsAsync(factory, signedIn.AccessToken));
        asha.Client.Dispose();
    }

    [Fact]
    public async Task RuntimeRole_SeesOnlyItsOwnUsersKeysAndCannotChangeThem()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var asha = await actors.RegisterAndVerifyAsync("Asha", "asha@rls-keys.in");
        var vikram = await actors.RegisterAndVerifyAsync("Vikram", "vikram@rls-keys.in");
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), asha.AccessToken);
        var created = await GarageActors.ReadAsync<CreateWorkshopResponse>(
            await client.PostAsJsonAsync("/api/workshops", Request("Apex Motors", Guid.NewGuid()), GarageApiFactory.JsonOptions));

        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();
        Assert.Equal(0L, await CountKeysAsync(runtime, null));
        Assert.Equal(0L, await CountKeysAsync(runtime, vikram.User.Id));
        Assert.Equal(1L, await CountKeysAsync(runtime, asha.User.Id));

        await using var tx = await runtime.BeginTransactionAsync();
        await ExecAsync(runtime, tx, $"SELECT set_config('app.staff_user_id', '{vikram.User.Id}', true)");
        var forged = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(
            runtime,
            tx,
            "INSERT INTO workshop_creation_keys (staff_user_id, key, content_hash, workshop_id, created_at) " +
            $"VALUES ('{asha.User.Id}', '{Guid.NewGuid()}', '\\x00', '{created.Workshop.Id}', now())"));
        Assert.Equal("42501", forged.SqlState);
        await tx.RollbackAsync();

        foreach (var sql in new[] { "UPDATE workshop_creation_keys SET key = key", "DELETE FROM workshop_creation_keys" })
        {
            await using var change = await runtime.BeginTransactionAsync();
            await ExecAsync(runtime, change, $"SELECT set_config('app.staff_user_id', '{asha.User.Id}', true)");
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(runtime, change, sql));
            Assert.Equal("42501", refused.SqlState);
            await change.RollbackAsync();
        }
    }

    [Fact]
    public async Task Migration_IsAdditiveOnADatabaseWithData_AndKeysWorkAfterIt()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var existing = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@upgrade.in", "Old Motors");

        // Step back to the previous migration (dropping only the new table), then upgrade over the existing rows.
        var options = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(db.MigratorConnectionString, npgsql => npgsql.MigrationsAssembly(typeof(GarageDbContext).Assembly.FullName))
            .UseSnakeCaseNamingConvention()
            .Options;
        await using (var context = new GarageDbContext(options))
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync("20261217101319_EstimatesWorkAndHandover");
            Assert.DoesNotContain("20261217185114_WorkshopCreationKeys", await context.Database.GetAppliedMigrationsAsync());
            await migrator.MigrateAsync();
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }

        NpgsqlConnection.ClearAllPools();
        var still = await existing.Client.GetAsync($"/api/workshops/{existing.Workshop.Id}");
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);

        var request = Request("New Motors", Guid.NewGuid());
        Assert.Equal(
            HttpStatusCode.Created,
            (await existing.Client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await existing.Client.PostAsJsonAsync("/api/workshops", request, GarageApiFactory.JsonOptions)).StatusCode);
        existing.Client.Dispose();
    }

    private static CreateWorkshopRequest Request(string name, Guid key) =>
        new(name, "+919876543210", "12 Main Road, Pune", RequestKey: key);

    private static async Task<IReadOnlyList<WorkshopSummaryDto>> MembershipsAsync(GarageApiFactory factory, string accessToken)
    {
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), accessToken);
        var me = await client.GetFromJsonAsync<CurrentStaffResponse>("/api/auth/me", GarageApiFactory.JsonOptions);
        return me!.Workshops;
    }

    private static string? ReadCode(string body)
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<long> CountKeysAsync(NpgsqlConnection runtime, Guid? staffUserId)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        if (staffUserId is { } id)
        {
            await ExecAsync(runtime, tx, $"SELECT set_config('app.staff_user_id', '{id}', true)");
        }

        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM workshop_creation_keys", runtime, tx);
        var count = (long)(await cmd.ExecuteScalarAsync())!;
        await tx.RollbackAsync();
        return count;
    }

    private static async Task<long> CountSessionsAsync(ClonedGarageDatabase db, Guid staffUserId, Guid workshopId)
    {
        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();
        await using var tx = await runtime.BeginTransactionAsync();
        await ExecAsync(runtime, tx, $"SELECT set_config('app.workshop_id', '{workshopId}', true)");
        await using var cmd = new NpgsqlCommand(
            $"SELECT count(*) FROM staff_sessions WHERE staff_user_id = '{staffUserId}'",
            runtime,
            tx);
        var count = (long)(await cmd.ExecuteScalarAsync())!;
        await tx.RollbackAsync();
        return count;
    }

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }
}
