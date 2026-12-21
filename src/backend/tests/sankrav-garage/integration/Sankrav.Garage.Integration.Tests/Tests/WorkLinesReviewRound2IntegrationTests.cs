using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Application.Features.Work.Handlers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Second review round on lines and totals: one approved total on the Work tab and the completion (removed approved
/// lines included), lines from a removed favourite stay editable, a mechanic who cannot see prices never changes a set
/// price, and two first saves of the work settings both succeed.
/// </summary>
[Collection("Garage Integration")]
public sealed class WorkLinesReviewRound2IntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private string Blob => azurite.ConnectionString;

    [Fact]
    public async Task ApprovedTotal_CountsARemovedApprovedLine_OnTheWorkTabAndTheCompletion_ButNotTheNextEstimate()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "approved-total@g.in", "KL07AT0001", "at@gmail.com");
        var client = owner.Client;
        var work = await Stage5.GetWorkAsync(client, job.Id);
        work = await Stage5.AddLineAsync(client, job.Id, work.Revision, Stage5.Line(JobLineKind.Part, "Engine oil", "L", "4", 60_000));
        work = await Stage5.AddLineAsync(client, job.Id, work.Revision, Stage5.Line(JobLineKind.Part, "Oil filter", "pc", "1", 35_000));
        var oil = work.Lines.Single(l => l.Description == "Engine oil").Id;
        var filter = work.Lines.Single(l => l.Description == "Oil filter").Id;
        var v1 = await Stage5.CreateEstimateAsync(client, job.Id, work.Revision);
        var recorded = await WorkCalls.RecordApprovalAsync(client, v1.Document.Id, (oil, true), (filter, true));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);

        work = await Stage5.GetWorkAsync(client, job.Id);
        Assert.Equal(HttpStatusCode.OK, (await WorkCalls.RemoveLineAsync(client, job.Id, filter, work.Revision)).StatusCode);
        work = await Stage5.GetWorkAsync(client, job.Id);
        Assert.Equal(275_000, work.ApprovedTotalPaise);

        work = await Stage5.AddLineAsync(client, job.Id, work.Revision, Stage5.Line(JobLineKind.Labour, "Disc skim", "job", "1", 40_000));
        var v2 = await Stage5.CreateEstimateAsync(client, job.Id, work.Revision);
        var used = await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/lines/{oil}/entries",
            new WorkEntryRequest(Guid.NewGuid(), "4"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        work = await GarageActors.ReadAsync<JobWorkDto>(used);

        // The next estimate's "already approved" covers only the lines on it (the oil), so with the disc skim it adds
        // up to the estimate's total; the removed filter is not on that estimate (round 3).
        var estimate = v2.Document.Estimate!;
        Assert.Equal((240_000L, 40_000L, 280_000L), (estimate.ApprovedBeforePaise, estimate.NeedsApprovalPaise, estimate.TotalPaise));
        Assert.Equal(275_000, v2.Work.ApprovedTotalPaise);

        var completed = await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/completion",
            new CompleteJobRequest(work.Revision, Guid.NewGuid(), DifferenceReason: "Filter was not needed"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
        var summary = (await GarageActors.ReadAsync<WorkDocumentResult>(completed)).Document.Completion!;
        Assert.Equal(275_000, summary.ApprovedTotalPaise);
    }

    [Fact]
    public async Task LineFromARemovedFavourite_StaysEditable_ButTheRemovedFavouriteCannotBeChosenAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "fav-removed@g.in", "KL07FR0001", "fr@gmail.com");
        var favourite = await WorkCalls.CreateFavouriteAsync(owner.Client, "Air filter", 50_000);
        var airFilter = Stage5.Line(JobLineKind.Part, "Air filter", "pc", "1", 0);
        var fromFavourite = airFilter with { UnitPricePaise = null, FavouriteId = favourite.Id };
        var work = await Stage5.GetWorkAsync(owner.Client, job.Id);
        work = await Stage5.AddLineAsync(owner.Client, job.Id, work.Revision, fromFavourite);
        var lineId = work.Lines.Single().Id;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/favourites/{favourite.Id}")).StatusCode);

        var edited = await WorkCalls.UpdateLineAsync(owner.Client, job.Id, lineId, work.Revision, fromFavourite with { Quantity = "2" });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        work = await GarageActors.ReadAsync<JobWorkDto>(edited);
        var line = work.Lines.Single();
        Assert.Equal(("2", (long?)50_000, (Guid?)favourite.Id), (line.PlannedQuantity, line.UnitPricePaise, line.FavouriteId));

        var chosenAgain = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/lines",
            fromFavourite with { ExpectedRevision = work.Revision },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.NotFound, chosenAgain.StatusCode);
        Assert.Equal("Line.FavouriteNotFound", await WorkCalls.ErrorCodeAsync(chosenAgain));
    }

    [Fact]
    public async Task MechanicWhoCannotSeePrices_SwitchingAFavourite_NeverChangesAPriceAnAdviserSet()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "blind-fav@g.in", "KL07BF0001", "bf@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "blind-fav-mech@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        await WorkCalls.HidePricesFromMechanicsAsync(owner.Client);
        var favourite = await WorkCalls.CreateFavouriteAsync(owner.Client, "Brake pads", 50_000);
        var work = await Stage5.GetWorkAsync(owner.Client, job.Id);
        var priced = Stage5.Line(JobLineKind.Part, "Brake pads", "set", "1", 180_000);
        work = await Stage5.AddLineAsync(owner.Client, job.Id, work.Revision, priced);
        var lineId = work.Lines.Single().Id;

        var switched = priced with { UnitPricePaise = null, FavouriteId = favourite.Id };
        var response = await WorkCalls.UpdateLineAsync(mechanic.Client, job.Id, lineId, work.Revision, switched);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var line = (await Stage5.GetWorkAsync(owner.Client, job.Id)).Lines.Single();
        Assert.Equal(180_000, line.UnitPricePaise);

        // A line with no price yet does take the newly chosen favourite's price.
        work = await Stage5.GetWorkAsync(mechanic.Client, job.Id);
        var unpriced = Stage5.Line(JobLineKind.Part, "Wiper blades", "set", "1", 0) with { UnitPricePaise = null };
        work = await Stage5.AddLineAsync(mechanic.Client, job.Id, work.Revision, unpriced);
        var wipers = work.Lines.Single(l => l.Description == "Wiper blades").Id;
        var withFavourite = unpriced with { FavouriteId = favourite.Id };
        var fill = await WorkCalls.UpdateLineAsync(mechanic.Client, job.Id, wipers, work.Revision, withFavourite);
        Assert.Equal(HttpStatusCode.OK, fill.StatusCode);
        Assert.Equal(50_000, (await Stage5.GetWorkAsync(owner.Client, job.Id)).Lines.Single(l => l.Id == wipers).UnitPricePaise);
    }

    [Fact]
    public async Task TwoFirstSavesOfTheWorkSettingsAtOnce_BothSucceed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "settings-race@g.in", "Race Motors");
        using var second = GarageApiFactory.WithBearer(factory.CreateClient(), owner.Session.AccessToken);
        using var third = GarageApiFactory.WithBearer(factory.CreateClient(), owner.Session.AccessToken);

        var saves = await Task.WhenAll(
            new[] { owner.Client, second, third }.Select((client, i) => client.PutAsJsonAsync(
                "/api/workshop/work-settings",
                new WorkSettingsDto(i + 2, i % 2 == 0),
                GarageApiFactory.JsonOptions)));

        Assert.All(saves, s => Assert.Equal(HttpStatusCode.OK, s.StatusCode));
        var saved = await GarageActors.ReadAsync<WorkSettingsDto>(await owner.Client.GetAsync("/api/workshop/work-settings"));
        Assert.InRange(saved.ApprovalLinkDays, 2, 4);
    }
}
