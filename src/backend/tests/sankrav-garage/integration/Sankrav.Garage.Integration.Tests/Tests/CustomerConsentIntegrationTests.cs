using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using static Sankrav.Garage.Integration.Tests.Tests.JobMessageIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>A message needs the customer's saved Yes. It has no time limit and is never assumed.</summary>
[Collection("Garage Integration")]
public sealed class CustomerConsentIntegrationTests(SharedPostgresFixture postgres)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlyASavedYes_LetsStaffSend_AndMessagesGetsItFirst()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "consent-flow@g.in");
        await ApprovalSql.ExecAsync(db, "UPDATE customers SET messages_allowed = NULL, messages_answer_id = NULL");

        // A customer from before Garage asked stays without an answer, also when an older app edits the name.
        Assert.Null((await EditAsync(owner.Client, job.CustomerId, "90000 11111", null)).MessagesAllowed);
        await AssertRefusedAsync(owner.Client, job.Id, JobMessageBlock.ConsentMissing);
        Assert.False((await EditAsync(owner.Client, job.CustomerId, "90000 11111", false)).MessagesAllowed);
        await AssertRefusedAsync(owner.Client, job.Id, JobMessageBlock.ConsentDeclined);
        Assert.True((await EditAsync(owner.Client, job.CustomerId, "90000 11111", true)).MessagesAllowed);

        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(owner.Client, job.Id, Guid.NewGuid())).StatusCode);
        await DispatchAsync(factory);
        var consent = Assert.Single(whatsApp.Consents);
        var sent = Assert.Single(whatsApp.Sent);
        Assert.Equal((sent.ConsentReference, sent.TemplateKey, sent.PhoneNumber),
            (consent.Reference, consent.TemplateKey, consent.PhoneNumber));

        var history = await owner.Client.GetFromJsonAsync<List<JobEventDto>>(
            $"/api/jobs/{job.Id}/history", GarageApiFactory.JsonOptions, Token);
        var answers = history!.SelectMany(e => e.Changes).Where(c => c.Field == CustomerChange.MessagesField);
        Assert.Equal(["no", "yes"], answers.Select(c => c.To).Order());
    }

    [Fact]
    public async Task AYesBelongsToItsNumber_AndANoToThePerson()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = Factory(db, new FakeWhatsApp());
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "consent-phone@g.in", "Apex Motors");
        var customer = await GarageActors.CreateCustomerAsync(owner.Client, "Ravi", "90000 11111");
        Assert.True(customer.MessagesAllowed);
        Assert.Null((await GarageActors.CreateCustomerAsync(owner.Client, "Old app", "90000 22222", null)).MessagesAllowed);

        Assert.True((await EditAsync(owner.Client, customer.Id, "+91 90000-11111", null)).MessagesAllowed);
        Assert.Null((await EditAsync(owner.Client, customer.Id, "90000 33333", null)).MessagesAllowed);
        Assert.False((await EditAsync(owner.Client, customer.Id, "90000 33333", false)).MessagesAllowed);
        Assert.False((await EditAsync(owner.Client, customer.Id, "90000 44444", null)).MessagesAllowed);
    }

    [Fact]
    public async Task TurnedOffAfterThePress_NothingLeaves()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "consent-off@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await EditAsync(owner.Client, job.CustomerId, "90000 11111", false);

        await DispatchAsync(factory);

        Assert.Empty(whatsApp.Consents);
        Assert.Empty(whatsApp.Sent);
        var message = Assert.Single((await ListAsync(owner.Client, job.Id)).Messages);
        Assert.Equal((JobMessageStatus.Failed, "ConsentWithdrawn"), (message.Status, message.Outcome));
    }

    [Fact]
    public async Task WithoutARegisteredConsent_TheMessageWaits_AndCanStillFailCleanly()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp { ConsentAnswer = ConsentOutcome.Unavailable };
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "consent-wait@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await DispatchAsync(factory);
        clock.Advance(TimeSpan.FromMinutes(2));
        await DispatchAsync(factory);
        Assert.Equal(2, whatsApp.Consents.Count);
        Assert.Single(whatsApp.Consents.Distinct());

        // Nothing was ever handed over, so staff may press the button again.
        clock.Advance(TimeSpan.FromHours(7));
        await DispatchAsync(factory);
        Assert.Empty(whatsApp.Sent);
        Assert.Equal("NotSentInTime", Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Outcome);

        whatsApp.ConsentAnswer = ConsentOutcome.Registered;
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await DispatchAsync(factory);
        Assert.Single(whatsApp.Sent);
    }

    [Fact]
    public async Task ARefusedConsent_IsTriedAgainOnlyWhileTheAnswerIsFresh()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp { ConsentAnswer = ConsentOutcome.Rejected };
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "consent-refused@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());

        await DispatchAsync(factory);
        Assert.Equal(JobMessageStatus.Waiting, Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Status);
        clock.Advance(TimeSpan.FromMinutes(11));
        await DispatchAsync(factory);

        Assert.Equal("ConsentRejected", Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Outcome);
        Assert.Empty(whatsApp.Sent);
    }

    [Fact]
    public async Task AnotherNumberOrNoAnswer_StopsAMessageThatIsWaiting()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "consent-number@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        Assert.True((await EditAsync(owner.Client, job.CustomerId, "90000 55555", true)).MessagesAllowed);
        await DispatchAsync(factory);

        // A row from before Garage asked has no answer to rely on.
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await ApprovalSql.ExecAsync(db, "UPDATE job_messages SET consent_answer_id = NULL WHERE status = 'Waiting'");
        await DispatchAsync(factory);

        Assert.Empty(whatsApp.Consents);
        Assert.Empty(whatsApp.Sent);
        var messages = (await ListAsync(owner.Client, job.Id)).Messages;
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m => Assert.Equal((JobMessageStatus.Failed, "ConsentWithdrawn"), (m.Status, m.Outcome)));
    }

    [Fact]
    public async Task TurnedOffAfterALostSend_IsUnconfirmed_AndNotSentAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp { Crashes = true };
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "consent-lost@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await DispatchAsync(factory);

        whatsApp.Crashes = false;
        await EditAsync(owner.Client, job.CustomerId, "90000 11111", false);
        clock.Advance(TimeSpan.FromMinutes(6));
        await DispatchAsync(factory);

        Assert.Single(whatsApp.Sent);
        Assert.Equal(JobMessageStatus.Unconfirmed, Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Status);
    }

    [Fact]
    public async Task AnAnswer_KeepsItsWording_UntilStaffSaveItAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "consent-wording@g.in");

        whatsApp.ConsentNotice = "notice-v2";
        whatsApp.ConsentAnswer = ConsentOutcome.Rejected;
        clock.Advance(TimeSpan.FromMinutes(11));
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await DispatchAsync(factory);
        Assert.Equal("notice-v1", Assert.Single(whatsApp.Consents).Notice);
        Assert.Equal("ConsentRejected", Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Outcome);

        whatsApp.ConsentAnswer = ConsentOutcome.Registered;
        await EditAsync(owner.Client, job.CustomerId, "90000 11111", true);
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await DispatchAsync(factory);
        Assert.Equal("notice-v2", whatsApp.Consents.Last().Notice);
        Assert.Single(whatsApp.Sent);
    }

    private static async Task AssertRefusedAsync(HttpClient client, Guid jobId, JobMessageBlock block)
    {
        Assert.Equal(block, Assert.Single((await ListAsync(client, jobId)).Options).Blocked);
        var response = await SendAsync(client, jobId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains($"Message.{block}", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
    }

    private static async Task<CustomerDto> EditAsync(HttpClient client, Guid customerId, string phone, bool? messagesAllowed)
    {
        var response = await client.PutAsJsonAsync(
            $"/api/customers/{customerId}",
            new CustomerRequest("Ravi", phone, MessagesAllowed: messagesAllowed),
            GarageApiFactory.JsonOptions,
            Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await GarageActors.ReadAsync<CustomerDto>(response);
    }
}
