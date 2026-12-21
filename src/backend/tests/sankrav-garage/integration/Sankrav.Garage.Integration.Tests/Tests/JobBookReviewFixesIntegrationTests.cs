using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class JobBookReviewFixesIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task JobSearch_ByPhone_FindsJobsOpenedWithAFormattedNumber()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@phone.in", "Phone Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "KA01AB1234");

        foreach (var term in new[] { "9000011111", "+91 90000 11111", "90000" })
        {
            var book = await owner.Client.GetFromJsonAsync<JobBookDto>(
                $"/api/jobs?search={Uri.EscapeDataString(term)}",
                GarageApiFactory.JsonOptions);
            Assert.Equal(job.Id, Assert.Single(book!.Jobs).Id);
        }
    }

    [Fact]
    public async Task NoteIds_AreOnlyUniqueWithinAWorkshop_SoAnotherWorkshopLearnsNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var ownerA = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@note-a.in", "Apex Motors");
        var ownerB = await actors.CreateOwnerWithWorkshopAsync("Vikram", "vikram@note-b.in", "Metro Auto");
        var jobA = await GarageActors.OpenJobAsync(ownerA.Client, "A Customer", "MH01AA0001");
        var jobB = await GarageActors.OpenJobAsync(ownerB.Client, "B Customer", "MH01BB0002");
        var noteId = Guid.NewGuid();

        var first = await JobBookIntegrationTests.PostNoteAsync(ownerA.Client, jobA.Id, noteId, "Brake pads ordered");
        Assert.True(first.IsSuccessStatusCode, first.StatusCode.ToString());

        // Workshop B reusing the same ID saves its own note instead of hearing that the ID is taken.
        var second = await JobBookIntegrationTests.PostNoteAsync(ownerB.Client, jobB.Id, noteId, "Different text");
        Assert.True(second.IsSuccessStatusCode, second.StatusCode.ToString());

        var detailB = await ownerB.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{jobB.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal("Different text", Assert.Single(detailB!.Notes).Body);
        var detailA = await ownerA.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{jobA.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal("Brake pads ordered", Assert.Single(detailA!.Notes).Body);
    }

    [Fact]
    public async Task MovingAVehicle_KeepsOldJobsWithTheOldCustomer_AndCancelledJobsSetNoLastReading()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@move.in", "Move Motors");
        var seller = await GarageActors.CreateCustomerAsync(owner.Client, "Old Owner", "+91 90000 33333");
        var buyer = await GarageActors.CreateCustomerAsync(owner.Client, "New Owner", "+91 90000 44444");
        var vehicle = await GarageActors.CreateVehicleAsync(owner.Client, seller.Id, "KL 07 CD 9090");

        var opened = await owner.Client.PostAsJsonAsync(
            "/api/jobs",
            GarageActors.OpenRequest(seller, vehicle),
            GarageApiFactory.JsonOptions);
        var oldJob = await GarageActors.ReadAsync<JobDetailDto>(opened);

        // A cancelled job's reading may be a typo; it must not become the vehicle's last reading.
        var cancel = await JobBookIntegrationTests.PostStatusAsync(owner.Client, oldJob.Id, 1, JobWorkStatus.Cancelled);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var afterCancel = Assert.Single(await SearchAsync(owner.Client, "KL07CD"));
        Assert.Null(Assert.Single(afterCancel.Vehicles).LastOdometerKm);

        var move = await owner.Client.PatchAsJsonAsync(
            $"/api/vehicles/{vehicle.Id}",
            new VehicleRequest(buyer.Id, vehicle.RegistrationNumber),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Equal(buyer.Id, (await GarageActors.ReadAsync<VehicleDto>(move)).CustomerId);

        var owners = await SearchAsync(owner.Client, "KL07CD");
        Assert.Equal(buyer.Id, Assert.Single(owners).Id);
        var oldDetail = await owner.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{oldJob.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal(seller.Id, oldDetail!.CustomerId);
        Assert.Equal("Old Owner", oldDetail.CustomerName);
    }

    private static async Task<List<CustomerDto>> SearchAsync(HttpClient client, string term) =>
        (await client.GetFromJsonAsync<List<CustomerDto>>(
            $"/api/customers?search={Uri.EscapeDataString(term)}",
            GarageApiFactory.JsonOptions))!;
}
