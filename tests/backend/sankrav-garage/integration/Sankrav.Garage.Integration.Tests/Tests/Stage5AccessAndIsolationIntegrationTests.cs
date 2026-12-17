using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Who may do what on Stage 5 data: mechanics cannot change customers or vehicles, record answers, cancel someone
/// else's request or download priced PDFs; an adviser's customer edit is recorded; and nothing of one workshop's
/// lines, estimates, requests, answers, favourites or alerts reaches another workshop, over HTTP or in the database
/// (hidden when read, unreadable with no workshop set, and refused when inserted for another workshop).
/// </summary>
[Collection("Garage Integration")]
public sealed class Stage5AccessAndIsolationIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private string Blob => azurite.ConnectionString;

    [Fact]
    public async Task Mechanic_IsRefused_CustomerAndVehicleEdits_RecordingAnswers_CancellingOthersRequests_AndPdfs()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "mech403@g.in", "KL07MF0001", "mf@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "mech403-m@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        var (_, work, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var m = mechanic.Client;
        var customer = new { name = "Someone Else", phone = "+91 90000 99999", email = "else@gmail.com" };

        var refused = new List<HttpResponseMessage>
        {
            await m.PutAsJsonAsync($"/api/customers/{job.CustomerId}", customer, GarageApiFactory.JsonOptions),
            await m.PatchAsJsonAsync($"/api/customers/{job.CustomerId}", customer, GarageApiFactory.JsonOptions),
            await m.PatchAsJsonAsync(
                $"/api/vehicles/{job.VehicleId}",
                new VehicleRequest(job.CustomerId, "KL07MF0009"),
                GarageApiFactory.JsonOptions),
            await WorkCalls.RecordApprovalAsync(m, documentId, (work.Lines.Single().Id, true)),
            await m.DeleteAsync($"/api/approval-requests/{work.Requests.Single().Id}"),
            await m.GetAsync($"/api/documents/{documentId}/pdf"),
        };

        Assert.All(refused, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Equal("Approval.CancelForbidden", await WorkCalls.ErrorCodeAsync(refused[4]));
        var after = await Stage5.GetWorkAsync(owner.Client, job.Id);
        Assert.Empty(after.Approvals);
        Assert.Equal(ApprovalRequestStatus.Sent, Assert.Single(after.Requests).Status);
        Assert.Equal(0L, await ApprovalSql.CountAsync(db, $"SELECT count(*) FROM customer_changes WHERE customer_id = '{job.CustomerId}'"));
    }

    [Fact]
    public async Task AdviserCustomerEdit_IsRecordedInTheJobHistoryAndTheCustomerChangeLog()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "adv-edit@g.in", "KL07AE0001", "ae@gmail.com");
        var adviser = await new GarageActors(factory).AddStaffAsync(owner, "Adi", "adv-edit-a@g.in", WorkshopRole.Adviser);

        var edited = await adviser.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new { name = "Ravi K Menon", phone = "+91 90000 22222", email = "ravi.new@gmail.com" },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var history = await GarageActors.ReadAsync<IReadOnlyList<JobEventDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/history"));
        var changed = Assert.Single(history, e => e.Kind == JobEventKind.CustomerChanged);
        Assert.Equal(adviser.MemberId, changed.MemberId);
        Assert.Equal(["email", "name", "phone"], changed.Changes.Select(c => c.Field).Order(StringComparer.Ordinal));
        Assert.Contains(changed.Changes, c => c is { Field: "email", To: "r•••@g•••.com" });
        Assert.DoesNotContain(changed.Changes, c => (c.To ?? string.Empty).Contains("22222", StringComparison.Ordinal));

        var rows = $"SELECT count(*) FROM customer_changes WHERE customer_id = '{job.CustomerId}' AND member_id = '{adviser.MemberId}'";
        Assert.Equal(3L, await ApprovalSql.CountAsync(db, rows));
    }

    [Fact]
    public async Task AnotherWorkshop_ReachesNoneOfTheStage5Records_OverHttpOrInTheDatabase()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var a = await SeedWorkshopAAsync(factory);
        var other = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Other", "iso-b@g.in", "Other Motors");
        var b = other.Client;
        var line = Stage5.Line(JobLineKind.Part, "Wipers", "set", "1", 10_000) with { ExpectedRevision = 1 };
        var favourite = new FavouriteRequest(JobLineKind.Part, "Stolen", null, null, "pc", 1);

        var attempts = new List<HttpResponseMessage>
        {
            await b.GetAsync($"/api/jobs/{a.JobId}/work"),
            await b.PostAsJsonAsync($"/api/jobs/{a.JobId}/lines", line, GarageApiFactory.JsonOptions),
            await b.PatchAsJsonAsync($"/api/jobs/{a.JobId}/lines/{a.LineId}", line, GarageApiFactory.JsonOptions),
            await b.PostAsJsonAsync(
                $"/api/jobs/{a.JobId}/lines/{a.LineId}/entries",
                new WorkEntryRequest(Guid.NewGuid(), "1"),
                GarageApiFactory.JsonOptions),
            await b.PostAsync($"/api/estimates/{a.DocumentId}/approval-requests", null),
            await WorkCalls.RecordApprovalAsync(b, a.DocumentId, (a.LineId, true)),
            await b.PostAsync($"/api/approval-requests/{a.RequestId}/resend", null),
            await b.DeleteAsync($"/api/approval-requests/{a.RequestId}"),
            await b.PutAsJsonAsync($"/api/favourites/{a.FavouriteId}", favourite, GarageApiFactory.JsonOptions),
            await b.DeleteAsync($"/api/favourites/{a.FavouriteId}"),
            await b.GetAsync($"/api/documents/{a.DocumentId}/pdf"),
        };

        Assert.All(attempts, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Empty(await GarageActors.ReadAsync<FavouriteDto[]>(await b.GetAsync("/api/favourites")));
        Assert.Empty((await ApprovalPage.AlertsAsync(b)).Alerts);
        await AssertDatabaseIsolationAsync(db, a.WorkshopId, other.Workshop.Id);
    }

    private sealed record WorkshopA(Guid WorkshopId, Guid JobId, Guid LineId, Guid DocumentId, Guid RequestId, Guid FavouriteId);

    /// <summary>One workshop with a row in every Stage 5 table, made through the API.</summary>
    private static async Task<WorkshopA> SeedWorkshopAAsync(GarageApiFactory factory)
    {
        var (owner, job) = await Stage5.SetupJobAsync(factory, "iso-a@g.in", "KL07IS0001", "is@gmail.com");
        var favourite = await WorkCalls.CreateFavouriteAsync(owner.Client, "Air filter", 50_000);
        await ApprovalPage.ChangeEmailAsync(owner.Client, job.CustomerId, "is.new@gmail.com");
        var (path, work, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var lineId = work.Lines.Single().Id;
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var decided = await ApprovalPage.DecideAsync(cust, path, cookie, ApprovalPage.Answers([(lineId, "approve")], "Go ahead"));
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        var used = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/lines/{lineId}/entries",
            new WorkEntryRequest(Guid.NewGuid(), "1"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        return new WorkshopA(owner.Workshop.Id, job.Id, lineId, documentId, work.Requests.Single().Id, favourite.Id);
    }

    /// <summary>
    /// As the runtime role: workshop A sees its own row in every Stage 5 table; scoped to workshop B none of them is
    /// visible, and none can be changed or removed.
    /// </summary>
    private static async Task AssertDatabaseIsolationAsync(ClonedGarageDatabase db, Guid workshopA, Guid workshopB)
    {
        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();
        await using (var own = await runtime.BeginTransactionAsync())
        {
            await SetWorkshopAsync(runtime, own, workshopA);
            foreach (var table in TenantPolicyAndSchemaTests.Stage5Tables)
            {
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table}", runtime, own);
                Assert.True((long)(await count.ExecuteScalarAsync())! > 0, $"workshop A has no {table} row");
            }

            await own.RollbackAsync();
        }

        await using (var tx = await runtime.BeginTransactionAsync())
        {
            await SetWorkshopAsync(runtime, tx, workshopB);
            await TenantPolicyAndSchemaTests.AssertStage5RowsHiddenAsync(runtime, tx, workshopA);
            await tx.RollbackAsync();
        }

        await AssertFailClosedOverPopulatedRowsAsync(runtime);
        foreach (var table in TenantPolicyAndSchemaTests.Stage5Tables)
        {
            await AssertCrossWorkshopInsertRefusedAsync(runtime, table, workshopA, workshopB);
        }
    }

    /// <summary>With no workshop set for the transaction, none of the (populated) Stage 5 tables shows a row.</summary>
    private static async Task AssertFailClosedOverPopulatedRowsAsync(NpgsqlConnection runtime)
    {
        await using var unscoped = await runtime.BeginTransactionAsync();
        foreach (var table in TenantPolicyAndSchemaTests.Stage5Tables)
        {
            await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table}", runtime, unscoped);
            Assert.True((long)(await count.ExecuteScalarAsync())! == 0, $"{table} shows rows with no workshop set");
        }

        await unscoped.RollbackAsync();
    }

    /// <summary>
    /// Scoped to workshop A, copying one of A's own rows into workshop B is refused by the row-level security policy
    /// (42501), not by a missing grant: the insert names every column, with a new ID and B's workshop ID.
    /// </summary>
    private static async Task AssertCrossWorkshopInsertRefusedAsync(
        NpgsqlConnection runtime,
        string table,
        Guid workshopA,
        Guid workshopB)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        await SetWorkshopAsync(runtime, tx, workshopA);
        var columns = new List<string>();
        await using (var list = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = @t " +
            "AND is_generated = 'NEVER' AND is_identity = 'NO' ORDER BY ordinal_position",
            runtime,
            tx))
        {
            list.Parameters.AddWithValue("t", table);
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                columns.Add(reader.GetString(0));
            }
        }

        Assert.Contains("workshop_id", columns);
        var values = columns.Select(c => c switch
        {
            "workshop_id" => $"'{workshopB}'::uuid",
            "id" => "gen_random_uuid()",
            _ => $"\"{c}\"",
        });
        var insert = $"INSERT INTO {table} ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) " +
            $"SELECT {string.Join(", ", values)} FROM {table} LIMIT 1";
        await using var copy = new NpgsqlCommand(insert, runtime, tx);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => copy.ExecuteNonQueryAsync());
        Assert.Equal("42501", refused.SqlState);
        Assert.Contains("row-level security", refused.MessageText, StringComparison.Ordinal);
        await tx.RollbackAsync();
    }

    private static async Task SetWorkshopAsync(NpgsqlConnection runtime, NpgsqlTransaction tx, Guid workshopId)
    {
        await using var set = new NpgsqlCommand($"SELECT set_config('app.workshop_id', '{workshopId}', true)", runtime, tx);
        await set.ExecuteNonQueryAsync();
    }
}
