using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using static Sankrav.Garage.Integration.Tests.Tests.JobMessageIntegrationTests;
using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

public sealed partial class AutomaticMessageIntegrationTests
{
    /// <summary>The customer hears of the final choice only after staff had the full time to stop it.</summary>
    [Fact]
    public async Task ADayChosenAgainWhileItsMessageIsLeaving_WaitsAnew_AndCanBeStopped()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-again@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(4));
        _whatsApp.Meanwhile = async () =>
        {
            await MoveAsync(client, jobId, First.AddDays(3));
            await MoveAsync(client, jobId, First.AddDays(4));
        };
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));

        await DispatchAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));
        var waiting = (await ListAsync(client, jobId)).Messages[0];
        Assert.Equal((JobMessageKind.JobDelayed, JobMessageStatus.Waiting), (waiting.Kind, waiting.Status));

        var stopped = await StopAsync(client, jobId, waiting.Id);
        Assert.True(stopped.IsSuccessStatusCode);
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));
    }

    /// <summary>The failure is saved together with what follows from it, so neither can get lost, not even after an outage.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task AFailureReportedWhileStaffSaveTheJob_IsTakenUpLater(int daysWithoutService)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "auto-busy@g.in", "Apex Motors");
        var adviser = await actors.AddStaffAsync(owner, "Meera", "auto-busy-2@g.in", WorkshopRole.Owner);
        var client = owner.Client;
        var jobId = await OpenAsync(client, await GarageActors.CreateCustomerAsync(client, "Ravi", "90000 11111"));
        await DispatchAsync(factory);
        _whatsApp.Status = new MessageDeliveryStatus("Accepted", null, 1, false);
        await MoveAsync(client, jobId, First.AddDays(4));
        await PassAsync(factory);
        await PassAsync(factory);
        await MoveAsync(adviser.Client, jobId, First.AddDays(3));
        _whatsApp.Status = new MessageDeliveryStatus("Failed", null, 2, false);
        var before = (await ListAsync(client, jobId)).Messages.Count;
        _clock.Advance(TimeSpan.FromDays(daysWithoutService));

        await ApprovalSql.WhileLockedAsync(db, $"SELECT id FROM jobs WHERE id = '{jobId}' FOR NO KEY UPDATE", async () =>
        {
            await PassAsync(factory);
            Assert.Equal(before, (await ListAsync(client, jobId)).Messages.Count);
        });

        _whatsApp.StatusFails = true;
        await PassAsync(factory);
        _whatsApp.StatusFails = false;
        for (var pass = 0; pass < 24; pass++)
        {
            await PassAsync(factory);
        }

        Assert.Equal(["5 March 2099", "4 March 2099"], Sent("garage_job_delayed").Select(m => Values(m)[2]));
        var correction = (await ListAsync(client, jobId)).Messages[0];
        Assert.Equal("Meera", correction.RequestedByName);
    }

    /// <summary>Staff send the newer estimate, so the old one does not go out by email, and its record keeps the number.</summary>
    [Fact]
    public async Task AnEstimateThatFailsAfterANewerOneWasMade_StaysAWhatsAppMessage()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        _whatsApp.Status = new MessageDeliveryStatus("Accepted", null, 1, false);
        await using var factory = await StartAsync(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "auto-newer@g.in");
        var saved = await owner.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new CustomerRequest("Ravi", "90000 11111", "ravi@example.com", MessagesAllowed: true),
            GarageApiFactory.JsonOptions,
            Token);
        Assert.True(saved.IsSuccessStatusCode);
        await SendEstimateAsync(owner.Client, job.Id);
        Assert.Equal(DocumentCodeEmailStatus.Sent, await FinalStatusAsync(owner.Client, job.Id));
        await EstimateAsync(owner.Client, job.Id);

        _whatsApp.Status = new MessageDeliveryStatus("Failed", null, 2, false);
        var request = Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests);
        for (var attempt = 0; attempt < 80 && request.EmailStatus == DocumentCodeEmailStatus.Sent; attempt++)
        {
            await Task.Delay(250, Token);
            request = Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests);
        }

        Assert.Equal(DocumentCodeEmailStatus.Failed, request.EmailStatus);
        Assert.DoesNotContain('@', request.RecipientEmailMasked);
        Assert.Empty(factory.EmailSender.ApprovalRequests);
    }
}
