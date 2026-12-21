using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>While the work is complete every document, work and approval write answers 409 Job.Closed.</summary>
[Collection("Garage Integration")]
public sealed class WorkCompleteWritesIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task WorkComplete_RefusesIntakeDocuments_AndEveryWorkAndApprovalWrite()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "wc-writes@g.in", "KL07WC0002", "writes@gmail.com");
        var client = owner.Client;
        var photoId = Guid.NewGuid();
        await SharedDocumentsIntegrationTests.UploadValidPhotoAsync(client, job.Id, photoId, PhotoKind.FuelGauge);
        var (_, work, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, client, job.Id, ("Brake pads", 180_000));
        var revision = await WorkCompleteReviewIntegrationTests.CompleteByStatusAsync(client, job.Id);

        foreach (var (name, call) in Writes(client, work, documentId, photoId, revision))
        {
            var response = await call();
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{name} returned {(int)response.StatusCode}");
            Assert.Equal("Job.Closed", await WorkCalls.ErrorCodeAsync(response));
        }

        Assert.Equal(revision, (await Stage5.GetWorkAsync(client, job.Id)).Revision);
    }

    private static (string Name, Func<Task<HttpResponseMessage>> Call)[] Writes(
        HttpClient client,
        JobWorkDto work,
        Guid documentId,
        Guid photoId,
        int revision)
    {
        var jobId = work.JobId;
        var line = work.Lines.Single();
        var requestId = work.Requests.Single().Id;
        return
        [
            ("intake document", () => client.PostAsJsonAsync(
                $"/api/jobs/{jobId}/documents",
                new CreateDocumentRequest(DocumentKind.Intake, revision, Guid.NewGuid(), "en-IN", [photoId]),
                GarageApiFactory.JsonOptions)),
            ("add line", () => client.PostAsJsonAsync(
                $"/api/jobs/{jobId}/lines",
                Stage5.Line(JobLineKind.Part, "Wiper", "pc", "1", 30_000) with { ExpectedRevision = revision },
                GarageApiFactory.JsonOptions)),
            ("edit line", () => WorkCalls.UpdateLineAsync(
                client, jobId, line.Id, revision, Stage5.Line(JobLineKind.Part, "Brake pads", "pc", "2", 180_000))),
            ("remove line", () => WorkCalls.RemoveLineAsync(client, jobId, line.Id, revision)),
            ("record use", () => client.PostAsJsonAsync(
                $"/api/jobs/{jobId}/lines/{line.Id}/entries",
                new WorkEntryRequest(Guid.NewGuid(), "1"),
                GarageApiFactory.JsonOptions)),
            ("estimate", () => client.PostAsJsonAsync(
                $"/api/jobs/{jobId}/estimates",
                new CreateEstimateRequest(revision, Guid.NewGuid(), "en-IN"),
                GarageApiFactory.JsonOptions)),
            ("send approval", () => client.PostAsync($"/api/estimates/{documentId}/approval-requests", null)),
            ("resend approval", () => client.PostAsync($"/api/approval-requests/{requestId}/resend", null)),
            ("record approval", () => WorkCalls.RecordApprovalAsync(client, documentId, (line.Id, true))),
        ];
    }
}
