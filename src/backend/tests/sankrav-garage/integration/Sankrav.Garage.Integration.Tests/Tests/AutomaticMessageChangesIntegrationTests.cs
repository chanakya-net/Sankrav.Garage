using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using static Sankrav.Garage.Integration.Tests.Tests.JobMessageIntegrationTests;
using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>The job changes again before the message left, or something around it is broken.</summary>
public sealed partial class AutomaticMessageIntegrationTests
{
    [Fact]
    public async Task ManyCorrectionsDuringTheWait_CountFromTheDayTheCustomerHasInMind()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-chain@g.in");

        // Later, then earlier than first told, then a little later again: still not a delay for the customer.
        await MoveAsync(client, jobId, First.AddDays(9));
        await MoveAsync(client, jobId, First.AddDays(-4));
        await MoveAsync(client, jobId, First.AddDays(-2));
        await PassAsync(factory);

        Assert.Empty(Sent("garage_job_delayed"));
        Assert.DoesNotContain((await ListAsync(client, jobId)).Options, o => o.Kind == JobMessageKind.JobDelayed);
    }

    [Fact]
    public async Task ADelayThatCouldNotLeaveYet_IsDroppedWhenTheDateChanges()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-held@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(2));
        _whatsApp.ConsentAnswer = ConsentOutcome.Unavailable;
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));

        await MoveAsync(client, jobId, First);
        _whatsApp.ConsentAnswer = ConsentOutcome.Registered;
        await PassAsync(factory);

        Assert.Empty(Sent("garage_job_delayed"));
    }

    /// <summary>The replacement could not be saved and neither could the stop, so the dispatcher is the last guard.</summary>
    [Fact]
    public async Task AnOutdatedDelay_NeverLeaves_EvenWhenItCouldNotBeStopped()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-outdated@g.in");
        await MoveAsync(client, jobId, First.AddDays(2));
        await ApprovalSql.ExecAsync(db, "ALTER TABLE job_messages ADD CONSTRAINT nothing_fits CHECK (false) NOT VALID");
        await MoveAsync(client, jobId, First.AddDays(8));
        await ApprovalSql.ExecAsync(db, "ALTER TABLE job_messages DROP CONSTRAINT nothing_fits");

        await PassAsync(factory);

        Assert.Empty(Sent("garage_job_delayed"));

        // Dropping it was the moment to find out that the day it should have told is still news.
        await PassAsync(factory);
        Assert.Equal("9 March 2099", Values(Assert.Single(Sent("garage_job_delayed")))[2]);
    }

    [Fact]
    public async Task AJobReopenedBeforeTheMessageLeft_IsNotCalledReady_UntilItIsCompletedAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-reopen@g.in");
        await DoApprovedWorkAsync(client, jobId);
        await CompleteAsync(client, jobId);
        await ChangeStatusAsync(client, jobId, JobWorkStatus.InProgress);
        await PassAsync(factory);
        Assert.Empty(Sent("garage_vehicle_ready"));

        await CompleteAsync(client, jobId);
        await PassAsync(factory);
        Assert.Single(Sent("garage_vehicle_ready"));
    }

    [Fact]
    public async Task OnlyAMessageThatWaitsForSecondThoughts_CanBeStopped()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-nostop@g.in");
        var received = Assert.Single((await ListAsync(client, jobId)).Messages);

        Assert.Equal(HttpStatusCode.Conflict, (await StopAsync(client, jobId, received.Id)).StatusCode);
        await DispatchAsync(factory);
        Assert.Single(Sent("garage_job_received"));
    }

    /// <summary>The customer was told a later day since, so the stopped message says nothing about the date they have in mind.</summary>
    [Fact]
    public async Task GoingBackToADayWhoseMessageWasStopped_IsNoDelayAfterALaterDayWasTold()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-back@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(2));
        await StopAsync(client, jobId, Waiting(await ListAsync(client, jobId)).Id);
        _clock.Advance(TimeSpan.FromSeconds(30));
        await MoveAsync(client, jobId, First.AddDays(4));
        await PassAsync(factory);
        Assert.Equal("5 March 2099", Values(Assert.Single(Sent("garage_job_delayed")))[2]);

        await MoveAsync(client, jobId, First.AddDays(2));
        await PassAsync(factory);

        Assert.Single(Sent("garage_job_delayed"));
    }

    [Fact]
    public async Task ADateCorrectedWhileItsMessageIsLeaving_IsToldInItsPlace()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-leaving@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(4));
        _whatsApp.Meanwhile = () => MoveAsync(client, jobId, First.AddDays(3));
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));

        await PassAsync(factory);

        Assert.Equal("4 March 2099", Values(Assert.Single(Sent("garage_job_delayed")))[2]);
    }

    /// <summary>Whether the earlier message arrived decides whether the correction is news.</summary>
    [Theory]
    [InlineData("Failed", true, 2)]
    [InlineData("Failed", false, 2)]
    [InlineData("Accepted", true, 1)]
    [InlineData("Accepted", false, 1)]
    public async Task ADateCorrectedAfterItsMessageLeft_WaitsForWhatBecameOfThatMessage(string fate, bool whileSending, int expected)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-fate@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(4));
        Task CorrectAsync() => MoveAsync(client, jobId, First.AddDays(3));
        _whatsApp.MeanwhileSending = whileSending ? CorrectAsync : null;
        await PassAsync(factory);
        if (!whileSending)
        {
            await CorrectAsync();
        }

        await PassAsync(factory);
        Assert.Single(Sent("garage_job_delayed"));

        _whatsApp.Status = new MessageDeliveryStatus(fate, null, 1, false);
        for (var pass = 0; pass < 6; pass++)
        {
            await PassAsync(factory);
        }

        Assert.Equal(expected, Sent("garage_job_delayed").Length);
    }

    [Fact]
    public async Task ADateClearedAndSetAgainWhileItsMessageIsLeaving_IsAFirstDate()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-reset@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(4));
        _whatsApp.Meanwhile = async () =>
        {
            await MoveAsync(client, jobId, null);
            await MoveAsync(client, jobId, First.AddDays(4));
        };

        await PassAsync(factory);
        await PassAsync(factory);

        Assert.Empty(Sent("garage_job_delayed"));
    }

    [Fact]
    public async Task AFirstDateMovedLaterMinutesAfterItWasSet_IsADelay()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-first@g.in");
        await MoveAsync(client, jobId, null);
        _clock.Advance(Wait);
        await MoveAsync(client, jobId, First);
        _clock.Advance(TimeSpan.FromMinutes(1));

        await MoveAsync(client, jobId, First.AddDays(2));
        await PassAsync(factory);

        Assert.Single(Sent("garage_job_delayed"));
    }

    /// <summary>WhatsApp took the message, so the correction was no news. Then it failed after all.</summary>
    [Fact]
    public async Task AMessageThatFailsAfterACorrection_MakesTheCorrectionNews()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-late-fail@g.in");
        await DispatchAsync(factory);
        _whatsApp.Status = new MessageDeliveryStatus("Accepted", null, 1, false);
        await MoveAsync(client, jobId, First.AddDays(4));
        await PassAsync(factory);
        await PassAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(3));
        await PassAsync(factory);
        Assert.Single(Sent("garage_job_delayed"));

        _whatsApp.Status = new MessageDeliveryStatus("Failed", null, 2, false);
        for (var pass = 0; pass < 12; pass++)
        {
            await PassAsync(factory);
        }

        Assert.Equal(["5 March 2099", "4 March 2099"], Sent("garage_job_delayed").Select(m => Values(m)[2]));
    }

    [Fact]
    public async Task ADelayDroppedBecauseTheDateWasSetAnew_IsToldAgain_WhenTheNewDateMovedToTheSameDay()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-anew@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(4));
        _whatsApp.Meanwhile = async () =>
        {
            await MoveAsync(client, jobId, null);
            await MoveAsync(client, jobId, First);
            await MoveAsync(client, jobId, First.AddDays(4));
        };
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));

        await PassAsync(factory);

        Assert.Equal("5 March 2099", Values(Assert.Single(Sent("garage_job_delayed")))[2]);
    }

    /// <summary>The same day chosen again is a new choice, which another desk may have stopped.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APressOnAnOldScreen_DoesNotTellALaterChoice(bool isSameDay)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-screen@g.in");
        await MoveAsync(client, jobId, First.AddDays(2));
        await StopAsync(client, jobId, (await ListAsync(client, jobId)).Messages[0].Id);
        var seen = (await ListAsync(client, jobId)).RecipientKey!;
        await MoveAsync(client, jobId, First.AddDays(4));
        if (isSameDay)
        {
            await MoveAsync(client, jobId, First.AddDays(2));
        }

        var newest = (await ListAsync(client, jobId)).Messages[0];
        await StopAsync(client, jobId, newest.Id);

        var pressed = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/messages",
            new SendJobMessageRequest(Guid.NewGuid(), JobMessageKind.JobDelayed, seen),
            GarageApiFactory.JsonOptions,
            Token);

        Assert.Equal(HttpStatusCode.Conflict, pressed.StatusCode);
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));
    }

    [Fact]
    public async Task AfterTheDateWasCleared_OlderMessagesDoNotCount()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        _whatsApp.Status = new MessageDeliveryStatus("Read", null, 1, false);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-older@g.in");
        await MoveAsync(client, jobId, First.AddDays(4));
        await PassAsync(factory);
        await MoveAsync(client, jobId, null);
        await MoveAsync(client, jobId, First);

        await MoveAsync(client, jobId, First.AddDays(2));
        await PassAsync(factory);

        Assert.Equal(["5 March 2099", "3 March 2099"], Sent("garage_job_delayed").Select(m => Values(m)[2]));
    }

    [Fact]
    public async Task AFirstDateAfterTheDateWasCleared_IsNoDelay_EvenOnADayWhoseMessageWasStopped()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-cleared@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(2));
        await StopAsync(client, jobId, Waiting(await ListAsync(client, jobId)).Id);
        _clock.Advance(Wait);
        await MoveAsync(client, jobId, null);
        _clock.Advance(Wait);

        await MoveAsync(client, jobId, First.AddDays(2));
        await PassAsync(factory);

        Assert.Empty(Sent("garage_job_delayed"));
    }

    /// <summary>The page would say that the estimate was replaced, so the older link stays in the workshop.</summary>
    [Fact]
    public async Task ALinkWhoseEstimateGotANewVersionMeanwhile_IsNotSent()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "auto-version@g.in");
        var versioned = new TaskCompletionSource();
        _whatsApp.Meanwhile = async () =>
        {
            await EstimateAsync(owner.Client, job.Id);
            versioned.SetResult();
        };

        await SendEstimateAsync(owner.Client, job.Id);
        await versioned.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
        await Task.Delay(TimeSpan.FromSeconds(1), Token);

        Assert.Empty(Sent("garage_estimate_ready"));
    }

    [Theory]
    [InlineData("ALTER TABLE message_templates RENAME TO message_templates_gone")]
    [InlineData("UPDATE message_templates SET definition = jsonb_set(definition::jsonb, '{body}', '[null, null, null]')")]
    public async Task BrokenTemplates_DoNotKeepAMessageFromBeingStopped(string breakage)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-stop-broken@g.in");
        await DispatchAsync(factory);
        await ChangeStatusAsync(client, jobId, JobWorkStatus.Cancelled);
        var message = Waiting(await ListAsync(client, jobId));
        await ApprovalSql.ExecAsync(db, breakage);

        Assert.Equal(HttpStatusCode.OK, (await StopAsync(client, jobId, message.Id)).StatusCode);
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_cancelled"));
    }

    [Fact]
    public async Task ResendingTwiceAtOnce_SendsOneNewLink()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        _whatsApp.Status = new MessageDeliveryStatus("Accepted", null, 1, false);
        await using var factory = await StartAsync(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "auto-resend@g.in");
        var request = Assert.Single((await SendEstimateAsync(owner.Client, job.Id)).Requests);
        Assert.Equal(DocumentCodeEmailStatus.Sent, await FinalStatusAsync(owner.Client, job.Id));
        _clock.Advance(TimeSpan.FromMinutes(1));

        for (var press = 0; press < 2; press++)
        {
            var resent = await owner.Client.PostAsync($"/api/approval-requests/{request.Id}/resend", null, Token);
            Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        }

        Assert.Equal(DocumentCodeEmailStatus.Sent, await FinalStatusAsync(owner.Client, job.Id));
        Assert.Equal(2, Sent("garage_estimate_ready").Length);
    }

    [Fact]
    public async Task UnreadableTemplates_DoNotStopTheWork()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-templates@g.in");
        await DoApprovedWorkAsync(client, jobId);
        await ApprovalSql.ExecAsync(db, "ALTER TABLE message_templates RENAME TO message_templates_gone");

        await CompleteAsync(client, jobId);

        Assert.False((await Stage5.GetWorkAsync(client, jobId)).CustomerGetsWhatsApp);
    }

    /// <summary>The page asks for the digits of the number that the link was made for, so the corrected number fails there.</summary>
    [Fact]
    public async Task AnEstimateForACorrectedNumber_GoesNowhere_AndStaffSeeThatItFailed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "auto-digits@g.in");
        Task SaveAsync(string phone) => owner.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new CustomerRequest("Ravi", phone, "ravi@example.com", MessagesAllowed: true),
            GarageApiFactory.JsonOptions,
            Token);
        await SaveAsync("90000 11111");
        _whatsApp.Meanwhile = async () =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await SaveAsync("90000 22222");
        };

        await SendEstimateAsync(owner.Client, job.Id);

        Assert.Equal(DocumentCodeEmailStatus.Failed, await FinalStatusAsync(owner.Client, job.Id));
        Assert.Empty(Sent("garage_estimate_ready"));
        Assert.Empty(factory.EmailSender.ApprovalRequests);
    }

    [Fact]
    public async Task PressingSendTwice_SendsOneLink()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        _whatsApp.Status = new MessageDeliveryStatus("Accepted", null, 1, false);
        await using var factory = await StartAsync(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "auto-twice@g.in");
        var documentId = await EstimateAsync(owner.Client, job.Id);

        var both = await Task.WhenAll(
            owner.Client.PostAsync($"/api/estimates/{documentId}/approval-requests", null, Token),
            owner.Client.PostAsync($"/api/estimates/{documentId}/approval-requests", null, Token));

        Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(DocumentCodeEmailStatus.Sent, await FinalStatusAsync(owner.Client, job.Id));
        Assert.Single(Sent("garage_estimate_ready"));
    }
}
