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
/// Work complete freezes the job: shares cannot change the customer, a status-only completion cannot be delivered,
/// a saved bill cannot be cleared at delivery, and the customer's answered or replaced links still say so.
/// </summary>
[Collection("Garage Integration")]
public sealed class WorkCompleteReviewIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task SharingDuringWorkComplete_CannotSaveTheEmailOnTheCustomer_ButALinkAloneIsAllowed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "wc-share@g.in", "KL07WC0001", "first@gmail.com");
        var client = owner.Client;
        var (_, _, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, client, job.Id, ("Brake pads", 180_000));
        await CompleteByStatusAsync(client, job.Id);

        var saving = await client.PostAsJsonAsync(
            $"/api/documents/{documentId}/links",
            new CreateDocumentLinkRequest("second@gmail.com", 7),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, saving.StatusCode);
        Assert.Equal("Job.Closed", await WorkCalls.ErrorCodeAsync(saving));

        var detail = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{job.Id}"));
        Assert.Equal("first@gmail.com", detail.CustomerEmail);
        var history = await GarageActors.ReadAsync<IReadOnlyList<JobEventDto>>(await client.GetAsync($"/api/jobs/{job.Id}/history"));
        Assert.DoesNotContain(history, e => e.Kind == JobEventKind.CustomerChanged);

        var oneOff = await client.PostAsJsonAsync(
            $"/api/documents/{documentId}/links",
            new CreateDocumentLinkRequest("family@gmail.com", 7, SaveEmailToCustomer: false),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, oneOff.StatusCode);
        var after = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{job.Id}"));
        Assert.Equal("first@gmail.com", after.CustomerEmail);
    }

    [Fact]
    public async Task StatusOnlyWorkComplete_HasNoCompletionSummary_SoDeliveryIsRefused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "wc-deliver@g.in", "KL07WC0003", "deliver@gmail.com");
        var revision = await CompleteByStatusAsync(owner.Client, job.Id);

        var delivered = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/delivery",
            new DeliverJobRequest(revision),
            GarageApiFactory.JsonOptions);

        Assert.Equal(HttpStatusCode.Conflict, delivered.StatusCode);
        Assert.Equal("Completion.NotCompleted", await WorkCalls.ErrorCodeAsync(delivered));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Delivery_WithABlankBillNumber_CannotClearTheSavedBill(string blank)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "wc-bill@g.in", "KL07WC0004", "bill@gmail.com");
        var (_, other) = await OpenSecondJobAsync(owner.Client);
        var withBill = await CompleteAsync(owner.Client, job.Id, "INV-77");
        var withoutBill = await CompleteAsync(owner.Client, other.Id, null);

        var cleared = await DeliverAsync(owner.Client, job.Id, withBill, blank);
        Assert.Equal(HttpStatusCode.Conflict, cleared.StatusCode);
        Assert.Equal("Job.Closed", await WorkCalls.ErrorCodeAsync(cleared));
        var kept = await DeliverAsync(owner.Client, job.Id, withBill, null);
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Equal("INV-77", (await GarageActors.ReadAsync<JobWorkDto>(kept)).Handover.ExternalBillNumber);

        // With no bill saved, a blank one is the same "no bill" and delivers.
        var none = await DeliverAsync(owner.Client, other.Id, withoutBill, blank);
        Assert.Equal(HttpStatusCode.OK, none.StatusCode);
        Assert.Null((await GarageActors.ReadAsync<JobWorkDto>(none)).Handover.ExternalBillNumber);
    }

    [Fact]
    public async Task DecisionDuringWorkComplete_OnAnsweredOrReplacedLinks_SaysSo_AndKeepsTheSession()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "wc-decide@g.in", "KL07WC0005", "decide@gmail.com");
        var (v1Path, v1Work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var v1Cookie = await ApprovalPage.VerifyAsync(cust, v1Path, job.JobNumber);
        var (v2Path, v2Work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Disc skim", 40_000));
        var v2Cookie = await ApprovalPage.VerifyAsync(cust, v2Path, job.JobNumber);
        var v2Items = v2Work.Lines.Where(l => l.Status == LineApprovalStatus.NeedsApproval).Select(l => (l.Id, "approve")).ToArray();
        var answered = await ApprovalPage.DecideAsync(cust, v2Path, v2Cookie, ApprovalPage.Answers(v2Items, "Go ahead please"));
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        await CompleteByStatusAsync(owner.Client, job.Id);

        var again = await ApprovalPage.DecideAsync(cust, v2Path, v2Cookie, ApprovalPage.Answers(v2Items, "Changed my mind"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.False(again.Headers.Contains("Set-Cookie"));

        var v1Items = v1Work.Lines.Select(l => (l.Id, "approve"));
        var replaced = await ApprovalPage.DecideAsync(cust, v1Path, v1Cookie, ApprovalPage.Answers(v1Items, "Go ahead please"));
        Assert.Equal(HttpStatusCode.Gone, replaced.StatusCode);
        Assert.Contains("This estimate has been replaced", await ApprovalPage.BodyAsync(replaced), StringComparison.Ordinal);
    }

    /// <summary>Moves the job to Work complete by status alone (no completion summary). Returns the new revision.</summary>
    internal static async Task<int> CompleteByStatusAsync(HttpClient client, Guid jobId)
    {
        var work = await Stage5.GetWorkAsync(client, jobId);
        var start = await JobBookIntegrationTests.PostStatusAsync(client, jobId, work.Revision, JobWorkStatus.InProgress);
        var active = await GarageActors.ReadAsync<JobDetailDto>(start);
        var finish = await JobBookIntegrationTests.PostStatusAsync(client, jobId, active.Revision, JobWorkStatus.WorkComplete);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);
        return (await GarageActors.ReadAsync<JobDetailDto>(finish)).Revision;
    }

    private static async Task<int> CompleteAsync(HttpClient client, Guid jobId, string? bill)
    {
        var work = await Stage5.AddLineAsync(client, jobId, (await Stage5.GetWorkAsync(client, jobId)).Revision, BrakePads);
        var lineId = work.Lines.Single().Id;
        var estimate = await Stage5.CreateEstimateAsync(client, jobId, work.Revision);
        Assert.Equal(HttpStatusCode.OK, (await WorkCalls.RecordApprovalAsync(client, estimate.Document.Id, (lineId, true))).StatusCode);
        var use = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/lines/{lineId}/entries", new WorkEntryRequest(Guid.NewGuid(), "1"), GarageApiFactory.JsonOptions);
        work = await GarageActors.ReadAsync<JobWorkDto>(use);
        var completed = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/completion",
            new CompleteJobRequest(work.Revision, Guid.NewGuid(), ExternalBillNumber: bill),
            GarageApiFactory.JsonOptions);
        Assert.True(completed.StatusCode == HttpStatusCode.Created, await completed.Content.ReadAsStringAsync());
        return (await GarageActors.ReadAsync<WorkDocumentResult>(completed)).Work.Revision;
    }

    private static JobLineRequest BrakePads => Stage5.Line(JobLineKind.Part, "Brake pads", "set", "1", 10_000);

    private static Task<HttpResponseMessage> DeliverAsync(HttpClient client, Guid jobId, int revision, string? bill) =>
        client.PostAsJsonAsync($"/api/jobs/{jobId}/delivery", new DeliverJobRequest(revision, bill), GarageApiFactory.JsonOptions);

    private static async Task<(Guid CustomerId, JobDetailDto Job)> OpenSecondJobAsync(HttpClient client)
    {
        var (customer, _, job) = await ApprovalPage.OpenJobAsync(client, "KL07WC0104", "second.job@gmail.com");
        return (customer.Id, job);
    }
}
