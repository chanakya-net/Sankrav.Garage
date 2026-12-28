using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class JobBookIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task VehicleFuelType_IsOptionalValidatedAndPreservedByOlderClients()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "fuel@cust.in", "Apex Motors");
        var customer = await GarageActors.CreateCustomerAsync(owner.Client, "Asha", "9123456789");
        var legacy = await GarageActors.CreateVehicleAsync(owner.Client, customer.Id, "KA01AA1234");
        Assert.Null(legacy.FuelType);

        var request = new VehicleRequest(customer.Id, "KA02BB5678", "Nexon", "electric");
        var options = GarageApiFactory.JsonOptions;
        var invalid = await owner.Client.PostAsJsonAsync("/api/vehicles", request with { FuelType = "unknown" }, options);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var created = await owner.Client.PostAsJsonAsync("/api/vehicles", request, options);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var vehicle = await created.Content.ReadFromJsonAsync<VehicleDto>(options);
        Assert.Equal("electric", vehicle!.FuelType);

        var edit = await owner.Client.PatchAsJsonAsync(
            $"/api/vehicles/{vehicle.Id}", new VehicleRequest(customer.Id, request.RegistrationNumber, "Nexon EV"), options);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var result = Assert.Single(await SearchAsync(owner.Client, "BB5678"));
        Assert.Equal("electric", result.Vehicles.Single(v => v.Id == vehicle.Id).FuelType);
    }

    [Fact]
    public async Task Customers_ShareAPhoneWithoutMerging_AndSearchNeverCrossesWorkshops()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var ownerA = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@cust-a.in", "Apex Motors");
        var ownerB = await actors.CreateOwnerWithWorkshopAsync("Vikram", "vikram@cust-b.in", "Metro Auto");

        var asha = await GarageActors.CreateCustomerAsync(ownerA.Client, "Asha Rao", "+91 98765 43210");
        var ravi = await GarageActors.CreateCustomerAsync(ownerA.Client, "Ravi Rao", "098765-43210");
        Assert.NotEqual(asha.Id, ravi.Id);
        var swift = await GarageActors.CreateVehicleAsync(ownerA.Client, asha.Id, "MH 12 AB 1234");
        await GarageActors.CreateVehicleAsync(ownerA.Client, ravi.Id, "KA-01-XY-9999");

        var byPhone = await SearchAsync(ownerA.Client, "9876543210");
        Assert.Equal(2, byPhone.Count);
        Assert.All(byPhone, c => Assert.Single(c.Vehicles));

        var byPartialRegistration = Assert.Single(await SearchAsync(ownerA.Client, "12ab"));
        Assert.Equal(asha.Id, byPartialRegistration.Id);
        Assert.Equal("MH 12 AB 1234", byPartialRegistration.Vehicles[0].RegistrationNumber);
        Assert.Equal(ravi.Id, Assert.Single(await SearchAsync(ownerA.Client, "xy 99")).Id);
        Assert.Equal(2, (await SearchAsync(ownerA.Client, "rao")).Count);

        // Workshop B sees none of A's customers, even with the same phone number, and cannot attach to them.
        Assert.Empty(await SearchAsync(ownerB.Client, "9876543210"));
        Assert.Empty(await SearchAsync(ownerB.Client, "MH12AB"));
        await GarageActors.CreateCustomerAsync(ownerB.Client, "Other Asha", "+91 98765 43210");
        Assert.Equal(2, (await SearchAsync(ownerA.Client, "9876543210")).Count);
        var crossVehicle = await ownerB.Client.PostAsJsonAsync(
            "/api/vehicles",
            new VehicleRequest(asha.Id, "DL 1 C 0001"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.NotFound, crossVehicle.StatusCode);
        var crossEdit = await ownerB.Client.PatchAsJsonAsync(
            $"/api/vehicles/{swift.Id}",
            new VehicleRequest(asha.Id, "HACKED"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.NotFound, crossEdit.StatusCode);

        var mechanic = await actors.AddStaffAsync(ownerA, "Mohan", "mohan@cust-a.in", WorkshopRole.Mechanic);
        Assert.Equal(HttpStatusCode.Forbidden, (await mechanic.Client.GetAsync("/api/customers?search=rao")).StatusCode);
    }

    [Fact]
    public async Task JobCustomer_LooksUpCurrentContactById_AndPreservesTheIntakeSnapshot()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "edit@cust-a.in", "Apex Motors");
        var other = await actors.CreateOwnerWithWorkshopAsync("Vikram", "edit@cust-b.in", "Metro Auto");
        var mechanic = await actors.AddStaffAsync(owner, "Mohan", "edit@mech.in", WorkshopRole.Mechanic);
        var job = await GarageActors.OpenJobAsync(owner.Client, "Original Name", "KA01XY1212", mechanic.MemberId);
        var path = $"/api/customers/{job.CustomerId}";
        await GarageActors.CreateCustomerAsync(owner.Client, "Duplicate phone", job.CustomerPhone);
        var update = await owner.Client.PatchAsJsonAsync(
            path,
            new CustomerRequest("Current Name", "9123456789", "contact@example.test"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var current = await owner.Client.GetFromJsonAsync<CustomerDto>(path, GarageApiFactory.JsonOptions);
        Assert.Equal(job.CustomerId, current!.Id);
        Assert.Equal("Current Name", current.Name);
        Assert.Equal("+91 91234 56789", current.Phone);
        Assert.Equal("contact@example.test", current.Email);
        Assert.Equal(job.VehicleId, Assert.Single(current.Vehicles).Id);
        var detail = await owner.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{job.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal(job.CustomerName, detail!.CustomerName);
        Assert.Equal(job.CustomerPhone, detail.CustomerPhone);
        Assert.Equal(current.Email, detail.CustomerEmail);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mechanic.Client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task OpenJob_FiveParallelRetriesWithOneKeyGiveOneJobAndOneNumber()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@retry.in", "Retry Motors");
        var customer = await GarageActors.CreateCustomerAsync(owner.Client, "Kiran", "+91 90000 22222");
        var vehicle = await GarageActors.CreateVehicleAsync(owner.Client, customer.Id, "TN 09 BZ 4321");
        var request = GarageActors.OpenRequest(customer, vehicle);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            using var phone = GarageApiFactory.WithBearer(factory.CreateClient(), owner.Session.AccessToken);
            return await phone.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions);
        })).ToArray();
        gate.SetResult();
        var responses = await Task.WhenAll(attempts);

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, r.StatusCode.ToString()));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        var jobs = await Task.WhenAll(responses.Select(GarageActors.ReadAsync<JobDetailDto>));
        Assert.Single(jobs.Select(j => j.Id).Distinct());
        Assert.Single(jobs.Select(j => j.JobNumber).Distinct());
        Assert.Equal("1", jobs[0].JobNumber);
        Assert.Equal(1, jobs[0].Revision);

        var book = await owner.Client.GetFromJsonAsync<JobBookDto>("/api/jobs", GarageApiFactory.JsonOptions);
        Assert.Single(book!.Jobs);

        // The same key with different content is refused; a new key opens the next number.
        var changed = request with { Intake = request.Intake! with { Complaint = "Different complaint" } };
        var reused = await owner.Client.PostAsJsonAsync("/api/jobs", changed, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal("Job.RequestKeyReused", await ReadCodeAsync(reused));

        var next = await owner.Client.PostAsJsonAsync(
            "/api/jobs",
            request with { RequestKey = Guid.NewGuid() },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        Assert.Equal("2", (await GarageActors.ReadAsync<JobDetailDto>(next)).JobNumber);
    }

    [Fact]
    public async Task Mechanic_SeesOnlyAssignedJobs_AndCannotCancelWorkInProgress()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@mech.in", "Mech Motors");
        var mechanic = await actors.AddStaffAsync(owner, "Mohan", "mohan@mech.in", WorkshopRole.Mechanic);

        var mine = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH01AA1111", mechanic.MemberId);
        var notMine = await GarageActors.OpenJobAsync(owner.Client, "Lata", "MH01BB2222");

        var book = await mechanic.Client.GetFromJsonAsync<JobBookDto>("/api/jobs", GarageApiFactory.JsonOptions);
        Assert.Equal(mine.Id, Assert.Single(book!.Jobs).Id);
        Assert.False(book.Jobs[0].IsAgeing);

        // A job that is not theirs looks exactly like a job that does not exist.
        var hidden = await mechanic.Client.GetAsync($"/api/jobs/{notMine.Id}");
        var missing = await mechanic.Client.GetAsync($"/api/jobs/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(await ReadCodeAsync(missing), await ReadCodeAsync(hidden));
        Assert.Equal(HttpStatusCode.NotFound, (await mechanic.Client.GetAsync($"/api/jobs/{notMine.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostNoteAsync(mechanic.Client, notMine.Id, Guid.NewGuid(), "x")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PostStatusAsync(mechanic.Client, notMine.Id, notMine.Revision, JobWorkStatus.InProgress)).StatusCode);

        // Mechanics cannot open jobs, edit intake or assign work.
        Assert.Equal(HttpStatusCode.Forbidden, (await mechanic.Client.PostAsJsonAsync("/api/jobs", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mechanic.Client.GetAsync("/api/jobs/assignees")).StatusCode);

        var started = await PostStatusAsync(mechanic.Client, mine.Id, 1, JobWorkStatus.InProgress);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var inProgress = await GarageActors.ReadAsync<JobDetailDto>(started);
        Assert.Equal(2, inProgress.Revision);
        Assert.DoesNotContain(JobWorkStatus.Cancelled, inProgress.AllowedStatuses);

        var cancel = await PostStatusAsync(mechanic.Client, mine.Id, 2, JobWorkStatus.Cancelled);
        Assert.Equal(HttpStatusCode.Forbidden, cancel.StatusCode);
        Assert.Equal("Job.StatusMoveForbidden", await ReadCodeAsync(cancel));

        var ownerCancel = await PostStatusAsync(owner.Client, mine.Id, 2, JobWorkStatus.Cancelled);
        Assert.Equal(HttpStatusCode.OK, ownerCancel.StatusCode);
        Assert.Equal(JobWorkStatus.Cancelled, (await GarageActors.ReadAsync<JobDetailDto>(ownerCancel)).WorkStatus);
    }

    [Fact]
    public async Task AnotherWorkshop_GuessingAJobIdOrNumber_LearnsNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var ownerA = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@iso-a.in", "Apex Motors");
        var ownerB = await actors.CreateOwnerWithWorkshopAsync("Vikram", "vikram@iso-b.in", "Metro Auto");
        var job = await GarageActors.OpenJobAsync(ownerA.Client, "Secret Customer", "GJ05ZZ7777");

        var get = await ownerB.Client.GetAsync($"/api/jobs/{job.Id}");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.DoesNotContain("Secret", await get.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.Client.GetAsync($"/api/jobs/{job.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostNoteAsync(ownerB.Client, job.Id, Guid.NewGuid(), "x")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostStatusAsync(ownerB.Client, job.Id, 1, JobWorkStatus.InProgress)).StatusCode);

        var byNumber = await ownerB.Client.GetFromJsonAsync<JobBookDto>(
            $"/api/jobs?search={job.JobNumber}",
            GarageApiFactory.JsonOptions);
        Assert.Empty(byNumber!.Jobs);

        // Each workshop counts its own job numbers.
        var bJob = await GarageActors.OpenJobAsync(ownerB.Client, "B Customer", "GJ05AA0001");
        Assert.Equal(job.JobNumber, bJob.JobNumber);

        var aDetail = await ownerA.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{job.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal(1, aDetail!.Revision);
        Assert.Empty(aDetail.Notes);
    }

    internal static Task<HttpResponseMessage> PostStatusAsync(
        HttpClient client,
        Guid jobId,
        int expectedRevision,
        JobWorkStatus status,
        JobDelayReason? delay = null) =>
        client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/status",
            new ChangeJobStatusRequest(expectedRevision, status, delay),
            GarageApiFactory.JsonOptions);

    internal static Task<HttpResponseMessage> PostNoteAsync(HttpClient client, Guid jobId, Guid noteId, string body) =>
        client.PostAsJsonAsync($"/api/jobs/{jobId}/notes", new AddJobNoteRequest(noteId, body), GarageApiFactory.JsonOptions);

    internal static async Task<string?> ReadCodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<List<CustomerDto>> SearchAsync(HttpClient client, string term) =>
        (await client.GetFromJsonAsync<List<CustomerDto>>(
            $"/api/customers?search={Uri.EscapeDataString(term)}",
            GarageApiFactory.JsonOptions))!;
}
