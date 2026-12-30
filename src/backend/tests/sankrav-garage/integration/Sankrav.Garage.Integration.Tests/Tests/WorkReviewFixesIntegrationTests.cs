using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals.Handlers;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Application.Features.Work.Handlers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using static Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Stage 5 review fixes, end to end: used declined work blocks completion, client-made entry IDs, optional
/// line explanations, hidden prices for mechanics, removed approved work, request clean-up and handover consistency.
/// </summary>
[Collection("Garage Integration")]
public sealed class WorkReviewFixesIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task StaffRecordedPartialApproval_UsedDeclinedLine_BlocksCompletionWithItsId()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "fix-owner1@g.in", "KL07FX0001", "fix1@gmail.com");
        var client = owner.Client;
        await MarkWaitingForApprovalAsync(client, job);
        var work = await GetWorkAsync(client, job.Id);
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Part, "Engine oil", "L", "4", 60_000));
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Part, "Wiper blades", "set", "1", 35_000));
        var oil = work.Lines.Single(l => l.Description == "Engine oil").Id;
        var wipers = work.Lines.Single(l => l.Description == "Wiper blades").Id;
        var v1 = await CreateEstimateAsync(client, job.Id, work.Revision);

        // The evidence note fits the 200-character column, or the answer is refused before anything is saved.
        var tooLong = await RecordApprovalAsync(client, v1.Document.Id, new string('e', 201), (oil, true), (wipers, false));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        var recorded = await RecordApprovalAsync(client, v1.Document.Id, "Customer rang at 10", (oil, true), (wipers, false));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        work = await GarageActors.ReadAsync<JobWorkDto>(recorded);
        var approval = Assert.Single(work.Approvals);
        Assert.Equal((ApprovalDecision.PartlyApproved, ApprovalMethod.Phone), (approval.Decision, approval.Method));
        Assert.Equal(JobApprovalState.CustomerDeclinedSome, work.ApprovalState);

        Assert.Contains(await HistoryChangesAsync(client, job.Id), c =>
            c is { Field: "delayReason", From: "WaitingForApproval", To: "None" });

        await RecordEntryAsync(client, job.Id, oil, new WorkEntryRequest(Guid.NewGuid(), "4"), HttpStatusCode.OK);
        await RecordEntryAsync(client, job.Id, wipers, new WorkEntryRequest(Guid.NewGuid(), "1"), HttpStatusCode.Conflict);
        var confirmed = new WorkEntryRequest(Guid.NewGuid(), "1", ConfirmDeclined: true);
        work = await RecordEntryAsync(client, job.Id, wipers, confirmed, HttpStatusCode.OK);
        Assert.Equal(JobLineAttention.UsedOnDeclined, work.Lines.Single(l => l.Id == wipers).Attention);

        var completed = await CompleteAsync(client, job.Id, work.Revision, "Oil only", null);
        Assert.Equal(HttpStatusCode.Conflict, completed.StatusCode);
        Assert.Equal("Completion.LinesNeedApproval", await ErrorCodeAsync(completed));
        Assert.Equal([wipers], await LineIdsAsync(completed));
    }

    private static async Task<Guid[]> LineIdsAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.GetProperty("lineIds").EnumerateArray().Select(e => e.GetGuid()).ToArray();
    }

    [Fact]
    public async Task WorkEntryId_ReusedOnAnotherJob_IsEntryIdTaken_ButAnotherWorkshopMayUseIt()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, first) = await SetupJobAsync(factory, "fix-owner2@g.in", "KL07FX0002", "fix2@gmail.com");
        var second = await GarageActors.OpenJobAsync(owner.Client, "Second Customer", "KL07FX0022");
        var firstLine = await AddOneLineAsync(owner.Client, first.Id);
        var secondLine = await AddOneLineAsync(owner.Client, second.Id);

        var entryId = Guid.NewGuid();
        await RecordEntryAsync(owner.Client, first.Id, firstLine, new WorkEntryRequest(entryId, "1"), HttpStatusCode.OK);

        // A retry of the same entry is saved once; the same ID on another job of the workshop is refused, not a 500.
        var retried = await RecordEntryAsync(owner.Client, first.Id, firstLine, new WorkEntryRequest(entryId, "1"), HttpStatusCode.OK);
        Assert.Single(retried.Lines.Single(l => l.Id == firstLine).Entries);
        var reused = await PostEntryAsync(owner.Client, second.Id, secondLine, new WorkEntryRequest(entryId, "1"));
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal("Work.EntryIdTaken", await ErrorCodeAsync(reused));

        // IDs are unique per workshop only: another workshop's phone can make the same one.
        var (otherOwner, otherJob) = await SetupJobAsync(factory, "fix-owner2b@g.in", "KL07FX0222", "fix2b@gmail.com");
        var otherLine = await AddOneLineAsync(otherOwner.Client, otherJob.Id);
        await RecordEntryAsync(otherOwner.Client, otherJob.Id, otherLine, new WorkEntryRequest(entryId, "1"), HttpStatusCode.OK);
    }

    [Fact]
    public async Task CorrectionWithoutNote_PersistsOnceOnRetry()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "correction@g.in", "KL07FX0044", "correction@gmail.com");
        var line = await AddOneLineAsync(owner.Client, job.Id);
        await RecordEntryAsync(owner.Client, job.Id, line, new WorkEntryRequest(Guid.NewGuid(), "1"), HttpStatusCode.OK);
        var correction = new WorkEntryRequest(Guid.NewGuid(), "-1", WorkEntryKind.Correction);
        await RecordEntryAsync(owner.Client, job.Id, line, correction, HttpStatusCode.OK);
        await RecordEntryAsync(owner.Client, job.Id, line, correction, HttpStatusCode.OK);

        var saved = Assert.Single((await GetWorkAsync(owner.Client, job.Id)).Lines);
        var entry = Assert.Single(saved.Entries, e => e.Kind == WorkEntryKind.Correction);
        Assert.Null(entry.Reason);
        Assert.Equal("0", saved.UsedQuantity);
    }

    [Fact]
    public async Task Estimate_WithoutExplanations_CanBeCreatedAndSent()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "fix-owner3@g.in", "KL07FX0003", "fix3@gmail.com");
        var work = await GetWorkAsync(owner.Client, job.Id);
        var bare = Line(JobLineKind.Part, "Oil filter", "pc", "1", 35_000) with { ReasonNeeded = null, ImpactIfNotDone = null };
        work = await AddLineAsync(owner.Client, job.Id, work.Revision, bare);
        work = await AddLineAsync(owner.Client, job.Id, work.Revision, bare with { Description = "Seal", ReasonNeeded = "Worn" });

        var estimate = await CreateEstimateAsync(owner.Client, job.Id, work.Revision);
        await SendForApprovalAsync(factory, owner.Client, estimate.Document.Id);
        Assert.Single((await GetWorkAsync(owner.Client, job.Id)).Requests);
    }

    [Fact]
    public async Task MechanicWithHiddenPrices_CannotSend_ReadsRedactedHistory_AndFavouriteNeverOverwritesPrices()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "fix-owner4@g.in", "KL07FX0004", "fix4@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "fix-mech4@g.in", WorkshopRole.Mechanic);
        await AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        await HidePricesFromMechanicsAsync(owner.Client);

        // The owner prices a line, then changes the price: history keeps the amounts.
        var lineId = await AddOneLineAsync(owner.Client, job.Id);
        var work = await GetWorkAsync(owner.Client, job.Id);
        var repriced = Line(JobLineKind.Part, "Brake pads", "set", "1", 190_000);
        work = await UpdateLineAsync(owner.Client, job.Id, lineId, work.Revision, repriced);
        Assert.Contains(await HistoryChangesAsync(owner.Client, job.Id), c => c is { Field: "unitPricePaise", To: "190000" });
        var mechanicHistory = await HistoryChangesAsync(mechanic.Client, job.Id);
        Assert.DoesNotContain(mechanicHistory, c => c.Field.EndsWith("Paise", StringComparison.Ordinal));
        Assert.Contains(mechanicHistory, c => c is { Field: "priceChanged", To: "true" });

        // The mechanic cannot send, and the Work tab says so.
        var estimate = await CreateEstimateAsync(owner.Client, job.Id, work.Revision);
        Assert.False((await GetWorkAsync(mechanic.Client, job.Id)).Permissions.CanSendForApproval);
        Assert.True((await GetWorkAsync(owner.Client, job.Id)).Permissions.CanSendForApproval);
        var send = await mechanic.Client.PostAsync($"/api/estimates/{estimate.Document.Id}/approval-requests", null);
        Assert.Equal(HttpStatusCode.Forbidden, send.StatusCode);
        Assert.Equal("Approval.PricesHidden", await ErrorCodeAsync(send));

        await AssertPdfRefusedToMechanicAsync(factory, mechanic, estimate.Document.Id);
        await AssertFavouriteKeepsLinePricesAsync(owner, mechanic, job.Id);
    }

    private static async Task HidePricesFromMechanicsAsync(HttpClient owner)
    {
        var settings = await owner.PutAsJsonAsync(
            "/api/workshop/work-settings",
            new WorkSettingsDto(3, true),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
    }

    /// <summary>Defence in depth: priced content is refused to the mechanic even through the persistence layer.</summary>
    private static async Task AssertPdfRefusedToMechanicAsync(GarageApiFactory factory, WorkshopActor mechanic, Guid documentId)
    {
        await using var scope = factory.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var documents = scope.ServiceProvider.GetRequiredService<IDocumentPersistence>();
        var asMechanic = new WorkshopScope(mechanic.Workshop.Id, mechanic.MemberId, WorkshopRole.Mechanic);
        var pdf = await documents.LoadDocumentForPdfAsync(asMechanic, documentId, CancellationToken.None);
        Assert.Equal("Line.PricesHidden", pdf.FirstError.Code);
    }

    [Fact]
    public async Task RemovingAnApprovedLine_NeedsADifferenceReasonAtCompletion()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "fix-owner5@g.in", "KL07FX0005", "fix5@gmail.com");
        var client = owner.Client;
        var work = await GetWorkAsync(client, job.Id);
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Part, "Engine oil", "L", "4", 60_000));
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Part, "Oil filter", "pc", "1", 35_000));
        var oil = work.Lines.Single(l => l.Description == "Engine oil").Id;
        var filter = work.Lines.Single(l => l.Description == "Oil filter").Id;
        var v1 = await CreateEstimateAsync(client, job.Id, work.Revision);
        Assert.Equal(HttpStatusCode.OK, (await RecordApprovalAsync(client, v1.Document.Id, null, (oil, true), (filter, true))).StatusCode);

        work = await GetWorkAsync(client, job.Id);
        using (var remove = new HttpRequestMessage(HttpMethod.Delete, $"/api/jobs/{job.Id}/lines/{filter}"))
        {
            remove.Content = JsonContent.Create(new RevisionOnlyRequest(work.Revision), options: GarageApiFactory.JsonOptions);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(remove)).StatusCode);
        }

        work = await RecordEntryAsync(client, job.Id, oil, new WorkEntryRequest(Guid.NewGuid(), "4"), HttpStatusCode.OK);
        var noReason = await CompleteAsync(client, job.Id, work.Revision, null, null);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal("Completion.DifferenceReasonRequired", await ErrorCodeAsync(noReason));

        var completed = await CompleteAsync(client, job.Id, work.Revision, "Filter was not needed", null);
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
        var summary = (await GarageActors.ReadAsync<WorkDocumentResult>(completed)).Document.Completion!;
        Assert.Equal((240_000L, 275_000L, -35_000L), (summary.TotalPaise, summary.ApprovedTotalPaise, summary.DifferencePaise));
    }

    [Fact]
    public async Task CancellingTheJob_CancelsItsOpenRequest_AndMechanicsCanCancelOnlyTheirOwn()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "fix-owner6@g.in", "KL07FX0006", "fix6@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "fix-mech6@g.in", WorkshopRole.Mechanic);
        await AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        await AddOneLineAsync(owner.Client, job.Id);
        var work = await GetWorkAsync(owner.Client, job.Id);
        var estimate = await CreateEstimateAsync(owner.Client, job.Id, work.Revision);
        await SendForApprovalAsync(factory, owner.Client, estimate.Document.Id);

        Assert.False(Assert.Single((await GetWorkAsync(mechanic.Client, job.Id)).Requests).CanCancel);
        Assert.True(Assert.Single((await GetWorkAsync(owner.Client, job.Id)).Requests).CanCancel);

        work = await GetWorkAsync(owner.Client, job.Id);
        var cancelled = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/status",
            new ChangeJobStatusRequest(work.Revision, JobWorkStatus.Cancelled),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

        work = await GetWorkAsync(owner.Client, job.Id);
        Assert.Null(work.OpenRequest);
        Assert.Equal(ApprovalRequestStatus.Cancelled, Assert.Single(work.Requests).Status);
        Assert.Contains(await HistoryChangesAsync(owner.Client, job.Id), c => c.Field == "approvalRequest");
    }

    [Fact]
    public async Task StaffAnswerOnANewerVersion_CancelsTheRequestStillOpenOnTheOlderOne()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "fix-owner7@g.in", "KL07FX0007", "fix7@gmail.com");
        var client = owner.Client;
        var pads = await AddOneLineAsync(client, job.Id);
        var work = await GetWorkAsync(client, job.Id);
        var v1 = await CreateEstimateAsync(client, job.Id, work.Revision);
        await SendForApprovalAsync(factory, client, v1.Document.Id);

        work = await GetWorkAsync(client, job.Id);
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Labour, "Disc skim", "job", "1", 40_000));
        var skim = work.Lines.Single(l => l.Description == "Disc skim").Id;
        var v2 = await CreateEstimateAsync(client, job.Id, work.Revision);
        var recorded = await RecordApprovalAsync(client, v2.Document.Id, "Approved in person", (pads, true), (skim, true));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);

        work = await GarageActors.ReadAsync<JobWorkDto>(recorded);
        Assert.Null(work.OpenRequest);
        var request = Assert.Single(work.Requests);
        Assert.Equal((v1.Document.Id, ApprovalRequestStatus.Cancelled), (request.DocumentId, request.Status));
        Assert.Equal(JobApprovalState.None, work.ApprovalState);
    }

    [Fact]
    public async Task CompletingAgainWithoutABillNumber_KeepsIt_DeliveryWithoutOne_ThenEditsAreRefused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "fix-owner8@g.in", "KL07FX0008", "fix8@gmail.com");
        var client = owner.Client;
        var line = await AddOneLineAsync(client, job.Id);
        var work = await GetWorkAsync(client, job.Id);
        var v1 = await CreateEstimateAsync(client, job.Id, work.Revision);
        Assert.Equal(HttpStatusCode.OK, (await RecordApprovalAsync(client, v1.Document.Id, null, (line, true))).StatusCode);
        work = await RecordEntryAsync(client, job.Id, line, new WorkEntryRequest(Guid.NewGuid(), "1"), HttpStatusCode.OK);

        var first = await GarageActors.ReadAsync<WorkDocumentResult>(await CompleteAsync(client, job.Id, work.Revision, null, "INV-9"));
        Assert.Equal("INV-9", first.Document.Completion!.ExternalBillNumber);
        var locked = await CompleteAsync(client, job.Id, first.Work.Revision, null, null);
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        var reopen = await JobBookIntegrationTests.PostStatusAsync(client, job.Id, first.Work.Revision, JobWorkStatus.InProgress);
        var current = await GarageActors.ReadAsync<JobDetailDto>(reopen);
        Assert.Null((await GetWorkAsync(client, job.Id)).Handover.CompletedAt);
        var againResponse = await CompleteAsync(client, job.Id, current.Revision, null, null);
        Assert.Equal(HttpStatusCode.Created, againResponse.StatusCode);
        var again = await GarageActors.ReadAsync<WorkDocumentResult>(againResponse);
        Assert.Equal("INV-9", again.Document.Completion!.ExternalBillNumber);
        Assert.Equal("INV-9", again.Work.Handover.ExternalBillNumber);

        var delivered = await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/delivery",
            new DeliverJobRequest(again.Work.Revision),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
        work = await GarageActors.ReadAsync<JobWorkDto>(delivered);
        Assert.Equal(JobWorkStatus.Delivered, work.WorkStatus);
        Assert.Equal(2, work.Handover.LatestCompletionVersion);

        var edit = await client.PatchAsJsonAsync(
            $"/api/jobs/{job.Id}/lines/{line}",
            Line(JobLineKind.Part, "Brake pads", "set", "2", 180_000) with { ExpectedRevision = work.Revision },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Equal("Job.Closed", await ErrorCodeAsync(edit));
    }

    /// <summary>
    /// A favourite brings its price only when it is newly chosen. Editing the line again with the same favourite, or
    /// with a typed price, never puts the favourite's price back.
    /// </summary>
    private static async Task AssertFavouriteKeepsLinePricesAsync(WorkshopActor owner, WorkshopActor mechanic, Guid jobId)
    {
        var created = await owner.Client.PostAsJsonAsync(
            "/api/favourites",
            new FavouriteRequest(JobLineKind.Part, "Air filter", "The air filter is blocked", "The engine loses power", "pc", 50_000),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var favourite = await GarageActors.ReadAsync<FavouriteDto>(created);
        var fromFavourite = Line(JobLineKind.Part, "Air filter", "pc", "1", 0) with { UnitPricePaise = null, FavouriteId = favourite.Id };

        var work = await GetWorkAsync(mechanic.Client, jobId);
        work = await AddLineAsync(mechanic.Client, jobId, work.Revision, fromFavourite);
        var lineId = work.Lines.Single(l => l.Description == "Air filter").Id;
        var cleared = fromFavourite with { ReasonNeeded = "", ImpactIfNotDone = "" };
        work = await UpdateLineAsync(mechanic.Client, jobId, lineId, work.Revision, cleared);
        Assert.Null(work.Lines.Single(l => l.Id == lineId).ReasonNeeded);
        Assert.Null(work.Lines.Single(l => l.Id == lineId).ImpactIfNotDone);
        Assert.Null(work.Lines.Single(l => l.Id == lineId).UnitPricePaise);
        Assert.Equal(50_000, PriceOf(await GetWorkAsync(owner.Client, jobId), lineId));

        work = await GetWorkAsync(owner.Client, jobId);
        work = await UpdateLineAsync(owner.Client, jobId, lineId, work.Revision, fromFavourite with { UnitPricePaise = 45_000 });
        Assert.Equal(45_000, PriceOf(work, lineId));

        work = await UpdateLineAsync(mechanic.Client, jobId, lineId, work.Revision, fromFavourite with { Quantity = "2" });
        Assert.Equal(45_000, PriceOf(await GetWorkAsync(owner.Client, jobId), lineId));
        Assert.Equal("2", work.Lines.Single(l => l.Id == lineId).PlannedQuantity);
    }

    private static long? PriceOf(JobWorkDto work, Guid lineId) => work.Lines.Single(l => l.Id == lineId).UnitPricePaise;

    private static async Task<Guid> AddOneLineAsync(HttpClient client, Guid jobId)
    {
        var work = await GetWorkAsync(client, jobId);
        work = await AddLineAsync(client, jobId, work.Revision, Line(JobLineKind.Part, "Brake pads", "set", "1", 180_000));
        return work.Lines.Single(l => l.Description == "Brake pads").Id;
    }

    private static async Task<JobWorkDto> UpdateLineAsync(HttpClient client, Guid jobId, Guid lineId, int revision, JobLineRequest line)
    {
        var response = await client.PatchAsJsonAsync(
            $"/api/jobs/{jobId}/lines/{lineId}",
            line with { ExpectedRevision = revision },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await GarageActors.ReadAsync<JobWorkDto>(response);
    }

    private static async Task AssignAsync(HttpClient client, Guid jobId, Guid memberId)
    {
        var job = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{jobId}"));
        var assigned = await client.PutAsJsonAsync(
            $"/api/jobs/{jobId}/assignment",
            new AssignJobRequest(job.Revision, memberId),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
    }

    private static async Task<HttpResponseMessage> RecordApprovalAsync(
        HttpClient client,
        Guid documentId,
        string? evidence,
        params (Guid LineId, bool Approve)[] items) =>
        await client.PostAsJsonAsync(
            $"/api/estimates/{documentId}/approval",
            new RecordApprovalRequest(
                "Ravi Kumar",
                ApprovalMethod.Phone,
                evidence,
                items.Select(i => new StaffItemDecision(
                    i.LineId,
                    i.Approve ? ApprovalLineDecision.Approved : ApprovalLineDecision.Declined,
                    null)).ToArray()),
            GarageApiFactory.JsonOptions);

    private static async Task<HttpResponseMessage> CompleteAsync(
        HttpClient client,
        Guid jobId,
        int revision,
        string? reason,
        string? bill) =>
        await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/completion",
            new CompleteJobRequest(revision, Guid.NewGuid(), DifferenceReason: reason, ExternalBillNumber: bill),
            GarageApiFactory.JsonOptions);

    private static async Task<HttpResponseMessage> PostEntryAsync(HttpClient client, Guid jobId, Guid lineId, WorkEntryRequest entry) =>
        await client.PostAsJsonAsync($"/api/jobs/{jobId}/lines/{lineId}/entries", entry, GarageApiFactory.JsonOptions);

    private static async Task<JobWorkDto> RecordEntryAsync(
        HttpClient client,
        Guid jobId,
        Guid lineId,
        WorkEntryRequest entry,
        HttpStatusCode expected)
    {
        var response = await PostEntryAsync(client, jobId, lineId, entry);
        Assert.Equal(expected, response.StatusCode);
        return expected == HttpStatusCode.OK ? await GarageActors.ReadAsync<JobWorkDto>(response) : null!;
    }

    private static async Task<IReadOnlyList<JobFieldChangeDto>> HistoryChangesAsync(HttpClient client, Guid jobId)
    {
        var response = await client.GetAsync($"/api/jobs/{jobId}/history");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = await GarageActors.ReadAsync<JobEventDto[]>(response);
        return events.SelectMany(e => e.Changes).ToArray();
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.GetProperty("code").GetString();
    }
}
