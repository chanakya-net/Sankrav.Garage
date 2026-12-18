using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Money;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class IntakeEstimateIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Theory]
    [InlineData(0L)]
    [InlineData(MoneyMath.MaxUnitPricePaise)]
    public async Task OpenJob_PreservesInclusiveEstimateLimits(long amount)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "limits@g.in", "Apex Motors");
        Assert.Equal(owner.Workshop.TimeZone, owner.Session.ActiveWorkshop!.TimeZone);
        var request = await RequestAsync(owner.Client, amount);
        var excessive = request with { Intake = request.Intake! with { RoughEstimatePaise = MoneyMath.MaxUnitPricePaise + 1 } };
        var rejected = await owner.Client.PostAsJsonAsync("/api/jobs", excessive, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var response = await owner.Client.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(amount, (await GarageActors.ReadAsync<JobDetailDto>(response)).Intake.RoughEstimatePaise);
    }

    [Fact]
    public async Task PreUpgradeKey_ReplaysUnpricedJobAndAllowsUnpricedReceiptInPersistence()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "legacy@g.in", "Apex Motors");
        var request = await RequestAsync(owner.Client, 100);
        var opened = await owner.Client.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions);
        var job = await GarageActors.ReadAsync<JobDetailDto>(opened);
        await RestoreLegacyRowsAsync(db.MigratorConnectionString, request, job.Id);

        var legacy = request with { Intake = request.Intake! with { RoughEstimatePaise = null } };
        var response = await owner.Client.PostAsJsonAsync("/api/jobs", legacy, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var replay = await GarageActors.ReadAsync<JobDetailDto>(response);
        Assert.Equal(job.Id, replay.Id);
        Assert.Null(replay.Intake.RoughEstimatePaise);
        var changed = await owner.Client.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        var created = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, job.Revision, Guid.NewGuid(), "en-IN", []),
            GarageApiFactory.JsonOptions);
        var version = await GarageActors.ReadAsync<DocumentVersionDto>(created);
        var mechanic = await actors.AddStaffAsync(owner, "Manu", "legacy-mech@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        await WorkCalls.HidePricesFromMechanicsAsync(owner.Client);
        await using var services = factory.Services.CreateAsyncScope();
        var documents = services.ServiceProvider.GetRequiredService<IDocumentPersistence>();
        var scope = new WorkshopScope(owner.Workshop.Id, mechanic.MemberId, WorkshopRole.Mechanic);
        var pdf = await documents.LoadDocumentForPdfAsync(scope, version.Id, CancellationToken.None);
        Assert.False(pdf.IsError);
        Assert.Null(pdf.Value.Content.Intake!.RoughEstimatePaise);
    }

    private static async Task<OpenJobRequest> RequestAsync(HttpClient client, long amount)
    {
        var customer = await GarageActors.CreateCustomerAsync(client, "Ravi", "+91 90000 11111");
        var vehicle = await GarageActors.CreateVehicleAsync(client, customer.Id, "KL07AB1234");
        var request = GarageActors.OpenRequest(customer, vehicle);
        return request with { Intake = request.Intake! with { RoughEstimatePaise = amount } };
    }

    private static async Task RestoreLegacyRowsAsync(string connection, OpenJobRequest request, Guid jobId)
    {
        // Freeze the original six fields independently of the current JobIntakeDetails serialization.
        var i = request.Intake!;
        var intake = new { i.OdometerKm, i.FuelLevel, i.Complaint, i.RequestedWork, i.Belongings, i.ExistingDamage };
        var hash = RequestFingerprint.Compute(
            RequestKeyScopes.OpenJob,
            new { request.CustomerId, request.VehicleId, Intake = intake, request.ExpectedHandover, request.AssigneeMemberId });
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE job_intakes SET rough_estimate_paise = NULL WHERE job_id = @job;
            UPDATE request_keys SET content_hash = @hash WHERE result_id = @job AND key = @key AND scope = 'jobs.open';
            """, conn);
        command.Parameters.AddWithValue("job", jobId);
        command.Parameters.AddWithValue("hash", Convert.FromHexString(hash));
        command.Parameters.AddWithValue("key", request.RequestKey);
        Assert.Equal(2, await command.ExecuteNonQueryAsync());
    }
}
