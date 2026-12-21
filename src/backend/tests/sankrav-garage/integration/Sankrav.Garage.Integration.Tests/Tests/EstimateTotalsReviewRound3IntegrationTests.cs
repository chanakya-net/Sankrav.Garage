using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Third review round: an estimate's "already approved" never counts a line twice (a line asked about again, or a
/// removed one), so the approval page adds up; a mechanic who cannot see prices cannot freeze an estimate; and a
/// first save of the document settings racing another save succeeds.
/// </summary>
[Collection("Garage Integration")]
public sealed class EstimateTotalsReviewRound3IntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private string Blob => azurite.ConnectionString;

    [Fact]
    public async Task ApprovedLineRaisedFrom1000To1500_IsAskedAboutAtTheNewPriceOnly_AndTheApprovalPageAddsUp()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "raised@g.in", "KL07RA0001", "ra@gmail.com");
        var client = owner.Client;
        var work = await Stage5.GetWorkAsync(client, job.Id);
        work = await Stage5.AddLineAsync(client, job.Id, work.Revision, Stage5.Line(JobLineKind.Part, "Brake pads", "set", "1", 100_000));
        var pads = work.Lines.Single().Id;
        var v1 = await Stage5.CreateEstimateAsync(client, job.Id, work.Revision);
        Assert.Equal(HttpStatusCode.OK, (await WorkCalls.RecordApprovalAsync(client, v1.Document.Id, (pads, true))).StatusCode);

        work = await Stage5.GetWorkAsync(client, job.Id);
        var raised = Stage5.Line(JobLineKind.Part, "Brake pads", "set", "1", 150_000);
        var edited = await WorkCalls.UpdateLineAsync(client, job.Id, pads, work.Revision, raised);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        work = await GarageActors.ReadAsync<JobWorkDto>(edited);
        var v2 = await Stage5.CreateEstimateAsync(client, job.Id, work.Revision);
        var estimate = v2.Document.Estimate!;
        Assert.Equal((0L, 150_000L, 150_000L), (estimate.ApprovedBeforePaise, estimate.NeedsApprovalPaise, estimate.TotalPaise));

        // The Work tab still shows what the customer agreed to so far (Rs 1,000).
        Assert.Equal(100_000, v2.Work.ApprovedTotalPaise);

        var path = await ApprovalPage.SendAsync(factory, client, v2.Document.Id);
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var page = await ApprovalPage.BodyAsync(await ApprovalPage.GetAsync(cust, path, cookie));
        Assert.Contains(Row("Needs your approval", "₹1,500"), page, StringComparison.Ordinal);
        Assert.Contains(Row("Total", "₹1,500"), page, StringComparison.Ordinal);
        Assert.DoesNotContain("₹2,500", page, StringComparison.Ordinal);

        // Declining everything leaves nothing approved on this estimate.
        var declined = await ApprovalPage.PostFormAsync(
            cust,
            $"{path}/review",
            cookie,
            ApprovalPage.Answers([(pads, "decline")], "Not this month"));
        Assert.Equal(HttpStatusCode.OK, declined.StatusCode);
        var confirm = await ApprovalPage.BodyAsync(declined);
        Assert.Contains(Row("Approved total", "₹0"), confirm, StringComparison.Ordinal);
        Assert.DoesNotContain("₹1,000", confirm, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemovedApprovedLine_IsNotInTheNextEstimatesAlreadyApproved_AndTheApprovalPageAddsUp()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "removed-ok@g.in", "KL07RO0001", "ro@gmail.com");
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

        var skim = Stage5.Line(JobLineKind.Labour, "Disc skim", "job", "1", 40_000);
        work = await Stage5.AddLineAsync(client, job.Id, work.Revision, skim);
        var v2 = await Stage5.CreateEstimateAsync(client, job.Id, work.Revision);
        var estimate = v2.Document.Estimate!;
        Assert.Equal((240_000L, 40_000L, 280_000L), (estimate.ApprovedBeforePaise, estimate.NeedsApprovalPaise, estimate.TotalPaise));
        Assert.Equal(275_000, v2.Work.ApprovedTotalPaise);

        var path = await ApprovalPage.SendAsync(factory, client, v2.Document.Id);
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var page = await ApprovalPage.BodyAsync(await ApprovalPage.GetAsync(cust, path, cookie));
        Assert.Contains(Row("Already approved", "₹2,400"), page, StringComparison.Ordinal);
        Assert.Contains(Row("Total", "₹2,800"), page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MechanicWithHiddenPrices_CannotFreezeAnEstimate_SoTheAdvisersLiveVersionStaysTheLatest()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "blind-est@g.in", "KL07BE0001", "be@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "blind-est-m@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        await WorkCalls.HidePricesFromMechanicsAsync(owner.Client);
        var (path, _, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));

        var work = await Stage5.GetWorkAsync(mechanic.Client, job.Id);
        var refused = await mechanic.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/estimates",
            new CreateEstimateRequest(work.Revision, Guid.NewGuid(), "en-IN"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("Approval.PricesHidden", await WorkCalls.ErrorCodeAsync(refused));

        var after = await Stage5.GetWorkAsync(owner.Client, job.Id);
        Assert.Equal(documentId, Assert.Single(after.Estimates).DocumentId);
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        Assert.Equal(HttpStatusCode.OK, (await ApprovalPage.GetAsync(cust, path, cookie)).StatusCode);

        // With prices shown again, the same mechanic can make the next version.
        await WorkCalls.HidePricesFromMechanicsAsync(owner.Client, hide: false);
        work = await Stage5.GetWorkAsync(mechanic.Client, job.Id);
        var allowed = await mechanic.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/estimates",
            new CreateEstimateRequest(work.Revision, Guid.NewGuid(), "en-IN"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
    }

    [Fact]
    public async Task TwoFirstSavesOfTheDocumentSettingsAtOnce_BothSucceed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "doc-settings-race@g.in", "Race Docs");
        using var second = GarageApiFactory.WithBearer(factory.CreateClient(), owner.Session.AccessToken);
        using var third = GarageApiFactory.WithBearer(factory.CreateClient(), owner.Session.AccessToken);
        using var fourth = GarageApiFactory.WithBearer(factory.CreateClient(), owner.Session.AccessToken);

        // All four saves wait at one gate, so they really leave together rather than one after the other.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> AfterGateAsync(Func<Task<HttpResponseMessage>> save)
        {
            await gate.Task;
            return await save();
        }

        var all = Task.WhenAll(
            new[] { owner.Client, second, third }
                .Select((client, i) => Task.Run(() => AfterGateAsync(() => client.PutAsJsonAsync(
                    "/api/workshop/document-settings",
                    new UpdateDocumentSettingsRequest(30 + i, i % 2 == 0, 10),
                    GarageApiFactory.JsonOptions))))
                .Append(Task.Run(() => AfterGateAsync(() => fourth.PutAsJsonAsync(
                    "/api/workshop/work-settings",
                    new WorkSettingsDto(5, true),
                    GarageApiFactory.JsonOptions)))));
        gate.SetResult();
        var saves = await all;

        Assert.All(saves, s => Assert.Equal(HttpStatusCode.OK, s.StatusCode));
        Assert.Equal(1L, await ApprovalSql.CountAsync(
            db,
            $"SELECT count(*) FROM workshop_document_settings WHERE workshop_id = '{owner.Workshop.Id}'"));
    }

    /// <summary>One row of a totals card on the customer's page, as rendered by PublicWorkHtml.AppendTotals.</summary>
    private static string Row(string label, string amount) => $"<span>{label}</span><span>{amount}</span>";
}
