using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Messages.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>A WhatsApp message leaves only after staff ask for it, once per number, and only to an Indian mobile.</summary>
[Collection("Garage Integration")]
public sealed class JobMessageIntegrationTests(SharedPostgresFixture postgres)
{
    private static readonly string[] ErrorCodes =
        ["Message.AlreadySent", "Message.PhoneNotIndian", "Message.TemplateUnavailable", "Message.Off",
            "Message.RecipientChanged", "Message.IdTaken"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpeningAJobSendsNothing_AndTheButtonSendsOneMessage()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-flow@g.in");

        Assert.Equal(0, await DispatchAsync(factory));
        Assert.Empty(whatsApp.Sent);
        Assert.Null(Assert.Single((await ListAsync(owner.Client, job.Id)).Options).Blocked);

        var id = Guid.NewGuid();
        var pressed = await SendAsync(owner.Client, job.Id, id);
        Assert.Equal(HttpStatusCode.Accepted, pressed.StatusCode);
        Assert.Equal(JobMessageStatus.Waiting, Assert.Single((await ReadAsync(pressed)).Messages).Status);
        // The browser repeats the request after a lost answer.
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(owner.Client, job.Id, id)).StatusCode);

        Assert.Equal(1, await DispatchAsync(factory));
        var sent = Assert.Single(whatsApp.Sent);
        Assert.Equal("+919000011111", sent.PhoneNumber);
        Assert.Equal("garage_job_received", sent.TemplateKey);
        Assert.Contains(new MessageField("3", job.JobNumber), sent.Body);
        Assert.NotEqual(id, sent.MessageId);

        var after = await ListAsync(owner.Client, job.Id);
        Assert.Equal(JobMessageStatus.Queued, Assert.Single(after.Messages).Status);
        Assert.Equal(JobMessageBlock.AlreadySent, Assert.Single(after.Options).Blocked);
        Assert.Equal("Message.AlreadySent", await ErrorAsync(await SendAsync(owner.Client, job.Id, Guid.NewGuid())));

        var history = await owner.Client.GetFromJsonAsync<List<JobEventDto>>(
            $"/api/jobs/{job.Id}/history", GarageApiFactory.JsonOptions, Token);
        Assert.Single(history!, e => e.Kind == JobEventKind.CustomerMessageRequested);
    }

    [Fact]
    public async Task AForeignNumber_IsRefused_UntilStaffTypeAnIndianOne()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-phone@g.in");

        foreach (var phone in new[] { "+65 8123 4567", "+1 900 001 1111" })
        {
            await SetPhoneAsync(owner.Client, job.CustomerId, phone);
            Assert.Null((await ListAsync(owner.Client, job.Id)).RecipientPhone);
            Assert.Equal("Message.PhoneNotIndian", await ErrorAsync(await SendAsync(owner.Client, job.Id, Guid.NewGuid())));
        }

        await SetPhoneAsync(owner.Client, job.CustomerId, "90000 22222");
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(owner.Client, job.Id, Guid.NewGuid())).StatusCode);
        await DispatchAsync(factory);
        Assert.Equal("+919000022222", Assert.Single(whatsApp.Sent).PhoneNumber);
    }

    [Fact]
    public async Task WhenMessagesIsDown_TheSameMessageIsRetried_AndItsStatusIsFollowed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp { Outcome = CustomerMessageOutcome.Unavailable };
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-retry@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());

        await DispatchAsync(factory);
        Assert.Equal(0, await DispatchAsync(factory)); // not due yet
        whatsApp.Outcome = CustomerMessageOutcome.Queued;
        clock.Advance(TimeSpan.FromSeconds(10));
        await DispatchAsync(factory);
        var sent = whatsApp.Sent.ToArray();
        Assert.Equal(2, sent.Length);
        Assert.Equal(sent[0].MessageId, sent[1].MessageId);
        Assert.Equal(sent[0].RequestedAt, sent[1].RequestedAt);
        Assert.Equal(sent[0].ExpiresAt, sent[1].ExpiresAt);
        Assert.Equal(sent[0].Body, sent[1].Body);

        // No status yet, then Messages cannot answer, then WhatsApp delivers it.
        clock.Advance(TimeSpan.FromMinutes(1));
        await DispatchAsync(factory);
        whatsApp.StatusFails = true;
        clock.Advance(TimeSpan.FromMinutes(1));
        await DispatchAsync(factory);
        Assert.Equal(JobMessageStatus.Queued, Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Status);
        whatsApp.StatusFails = false;
        whatsApp.Status = new MessageDeliveryStatus("Delivered", null, 4, false);
        clock.Advance(TimeSpan.FromMinutes(1));
        await DispatchAsync(factory);
        Assert.Equal(JobMessageStatus.Delivered, Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Status);
        whatsApp.Status = new MessageDeliveryStatus("Read", null, 5, false);
        clock.Advance(TimeSpan.FromHours(2));
        await DispatchAsync(factory);
        Assert.Equal(JobMessageStatus.Read, Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Status);
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, await DispatchAsync(factory));
        Assert.Equal(2, whatsApp.Sent.Count);
    }

    [Fact]
    public async Task ABlockedMessage_ShowsAsFailed_AndMayBeSentAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp { Status = new MessageDeliveryStatus("Suppressed", "ConsentRequired", 1, false) };
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-blocked@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await DispatchAsync(factory);
        clock.Advance(TimeSpan.FromSeconds(10));
        await DispatchAsync(factory);

        var blocked = await ListAsync(owner.Client, job.Id);
        var message = Assert.Single(blocked.Messages);
        Assert.Equal((JobMessageStatus.Failed, "ConsentRequired"), (message.Status, message.Outcome));
        Assert.Null(Assert.Single(blocked.Options).Blocked);
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(owner.Client, job.Id, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task AMessageNotSentInTime_IsGivenUp()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-late@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());

        clock.Advance(TimeSpan.FromHours(7));
        await DispatchAsync(factory);

        Assert.Empty(whatsApp.Sent);
        Assert.Equal(1L, await ApprovalSql.CountAsync(
            db, "SELECT count(*) FROM job_messages WHERE status = 'Failed' AND outcome = 'NotSentInTime'"));
    }

    [Fact]
    public async Task ALostConfirmation_IsNeverAReasonToSendASecondMessage()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp { Outcome = CustomerMessageOutcome.Unavailable };
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-lost@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());
        await DispatchAsync(factory);

        // Garage is down until the send window is over. The first attempt may have reached Messages.
        clock.Advance(TimeSpan.FromHours(7));
        await DispatchAsync(factory);
        Assert.Single(whatsApp.Sent);
        await AssertUnconfirmedAsync(owner.Client, job.Id);

        // Conflicting reports do not free the button either; the delivery receipt settles it.
        whatsApp.Status = new MessageDeliveryStatus("Failed", "ConflictingEvidence", 2, true);
        clock.Advance(TimeSpan.FromHours(1));
        await DispatchAsync(factory);
        await AssertUnconfirmedAsync(owner.Client, job.Id);
        whatsApp.Status = new MessageDeliveryStatus("Delivered", null, 3, false);
        clock.Advance(TimeSpan.FromHours(1));
        await DispatchAsync(factory);
        Assert.Equal(JobMessageStatus.Delivered, Assert.Single((await ListAsync(owner.Client, job.Id)).Messages).Status);
        Assert.Single(whatsApp.Sent);
    }

    [Fact]
    public async Task AMessageOnlyWaitingBehindAnotherOne_WasNeverAttempted()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var whatsApp = new FakeWhatsApp { Crashes = true };
        await using var factory = Factory(db, whatsApp, clock);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, first) = await OwnerWithJobAsync(factory, "msg-batch@g.in");
        var second = await GarageActors.OpenJobAsync(owner.Client, "Meera", "MH12CD5678");
        await SendAsync(owner.Client, first.Id, Guid.NewGuid());
        await SendAsync(owner.Client, second.Id, Guid.NewGuid());
        await DispatchAsync(factory);
        Assert.Single(whatsApp.Sent);

        whatsApp.Crashes = false;
        clock.Advance(TimeSpan.FromHours(7));
        await DispatchAsync(factory);

        Assert.Single(whatsApp.Sent);
        Assert.Equal(1L, await ApprovalSql.CountAsync(db, "SELECT count(*) FROM job_messages WHERE status = 'Unconfirmed'"));
        Assert.Equal(1L, await ApprovalSql.CountAsync(db, "SELECT count(*) FROM job_messages WHERE outcome = 'NotSentInTime'"));
    }

    [Fact]
    public async Task ANumberChangedAfterStaffSawIt_GetsNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-changed@g.in");
        var seen = (await ListAsync(owner.Client, job.Id)).RecipientKey!;
        await SetPhoneAsync(owner.Client, job.CustomerId, "90000 33333");

        Assert.Equal("Message.RecipientChanged", await ErrorAsync(await SendAsync(owner.Client, job.Id, Guid.NewGuid(), seen)));
        Assert.Empty((await ListAsync(owner.Client, job.Id)).Messages);
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(owner.Client, job.Id, id)).StatusCode);

        // The answer was lost and the number corrected again: the old ID must not look like a message to the new one.
        await SetPhoneAsync(owner.Client, job.CustomerId, "90000 44444");
        Assert.Equal("Message.IdTaken", await ErrorAsync(await SendAsync(owner.Client, job.Id, id)));
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(owner.Client, job.Id, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task OneMessageIdForTwoJobsAtOnce_IsSavedOnce()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, first) = await OwnerWithJobAsync(factory, "msg-twojobs@g.in");
        var second = await GarageActors.OpenJobAsync(owner.Client, "Meera", "MH12CD5678");

        for (var round = 0; round < 5; round++)
        {
            await ApprovalSql.ExecAsync(db, "DELETE FROM job_messages");
            var id = Guid.NewGuid();
            var keys = await Task.WhenAll(KeyAsync(owner.Client, first.Id), KeyAsync(owner.Client, second.Id));
            var answers = await Task.WhenAll(
                SendAsync(owner.Client, first.Id, id, keys[0]), SendAsync(owner.Client, second.Id, id, keys[1]));

            Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Accepted);
            Assert.Equal("Message.IdTaken", await ErrorAsync(answers.Single(a => a.StatusCode != HttpStatusCode.Accepted)));
            Assert.Equal(1L, await ApprovalSql.CountAsync(db, "SELECT count(*) FROM job_messages"));
            Assert.Equal(round + 1L, await ApprovalSql.CountAsync(
                db, "SELECT count(*) FROM job_events WHERE kind = 'CustomerMessageRequested'"));
        }
    }

    [Fact]
    public async Task TwoPeoplePressingAtOnce_SendOneMessage()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-race@g.in");

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(owner.Client, job.Id, Guid.NewGuid())));

        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Accepted);
        await Task.WhenAll(DispatchAsync(factory), DispatchAsync(factory));
        Assert.Single(whatsApp.Sent);
    }

    [Fact]
    public async Task OnlyTheDeskOfTheSameWorkshop_CanSend_AndOffOrUnpublishedSendsNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-access@g.in");
        Assert.Equal("Message.TemplateUnavailable", await ErrorAsync(await SendAsync(owner.Client, job.Id, Guid.NewGuid())));
        await PublishTemplateAsync(factory, whatsApp);

        var actors = new GarageActors(factory);
        var mechanic = await actors.AddStaffAsync(owner, "Manu", "msg-access-m@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(mechanic.Client, job.Id, Guid.NewGuid())).StatusCode);
        var other = await actors.CreateOwnerWithWorkshopAsync("Other", "msg-access-b@g.in", "Other Garage");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other.Client, job.Id, Guid.NewGuid())).StatusCode);

        whatsApp.IsEnabled = false;
        Assert.False((await ListAsync(owner.Client, job.Id)).Enabled);
        Assert.Equal("Message.Off", await ErrorAsync(await SendAsync(owner.Client, job.Id, Guid.NewGuid())));
        Assert.Equal(0L, await ApprovalSql.CountAsync(db, "SELECT count(*) FROM job_messages"));
    }

    [Fact]
    public async Task RowLevelSecurity_HidesOtherWorkshops_AndTheScanIsReadOnly()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await OwnerWithJobAsync(factory, "msg-rls@g.in");
        await SendAsync(owner.Client, job.Id, Guid.NewGuid());

        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync(Token);
        await using var tx = await runtime.BeginTransactionAsync(Token);
        Assert.Equal(0L, await ScalarAsync(runtime, "SELECT count(*) FROM job_messages"));
        await ScalarAsync(runtime, $"SELECT set_config('app.message_dispatch_cutoff', '{DateTimeOffset.UtcNow.AddDays(1):O}', true)");
        Assert.Equal(1L, await ScalarAsync(runtime, "SELECT count(*) FROM job_messages"));
        Assert.Equal(0L, await ScalarAsync(
            runtime, "WITH changed AS (UPDATE job_messages SET attempts = 9 RETURNING 1) SELECT count(*) FROM changed"));
        await ScalarAsync(runtime, $"SELECT set_config('app.workshop_id', '{Guid.NewGuid()}', true)");
        Assert.Equal(0L, await ScalarAsync(runtime, "SELECT count(*) FROM job_messages"));
    }

    private static GarageApiFactory Factory(ClonedGarageDatabase db, FakeWhatsApp whatsApp, TimeProvider? clock = null) =>
        new(db, timeProvider: clock)
        {
            Configure = builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ICustomerMessaging>();
                services.AddSingleton<ICustomerMessaging>(whatsApp);
            }),
        };

    private static async Task<(WorkshopActor Owner, JobDetailDto Job)> OwnerWithJobAsync(GarageApiFactory factory, string email)
    {
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", email, "Apex Motors");
        return (owner, await GarageActors.OpenJobAsync(owner.Client, "Ravi", "MH12AB1234"));
    }

    private static async Task PublishTemplateAsync(GarageApiFactory factory, FakeWhatsApp whatsApp)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await new MessageTemplateCatalog(scope.ServiceProvider.GetRequiredService<GarageDbContext>(), whatsApp, TimeProvider.System)
            .DownloadAsync(Token);
    }

    private static Task<int> DispatchAsync(GarageApiFactory factory) =>
        factory.Services.GetRequiredService<JobMessageDispatcher>().RunOnceAsync(Token);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, Guid jobId, Guid messageId, string? recipientKey = null) =>
        await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/messages",
            new SendJobMessageRequest(messageId, JobMessageKind.JobReceived, recipientKey ?? await KeyAsync(client, jobId)),
            GarageApiFactory.JsonOptions,
            Token);

    /// <summary>What the job screen holds. Someone who may not open the job, or a number that is refused, has none.</summary>
    private static async Task<string> KeyAsync(HttpClient client, Guid jobId)
    {
        using var response = await client.GetAsync($"/api/jobs/{jobId}/messages", Token);
        return response.IsSuccessStatusCode ? (await ReadAsync(response)).RecipientKey ?? "none" : "none";
    }

    private static async Task AssertUnconfirmedAsync(HttpClient client, Guid jobId)
    {
        var view = await ListAsync(client, jobId);
        Assert.Equal(JobMessageStatus.Unconfirmed, Assert.Single(view.Messages).Status);
        Assert.Equal(JobMessageBlock.AlreadySent, Assert.Single(view.Options).Blocked);
        Assert.Equal("Message.AlreadySent", await ErrorAsync(await SendAsync(client, jobId, Guid.NewGuid())));
    }

    private static async Task<JobMessagesDto> ListAsync(HttpClient client, Guid jobId) =>
        (await client.GetFromJsonAsync<JobMessagesDto>($"/api/jobs/{jobId}/messages", GarageApiFactory.JsonOptions, Token))!;

    private static Task<JobMessagesDto> ReadAsync(HttpResponseMessage response) => GarageActors.ReadAsync<JobMessagesDto>(response);

    private static async Task<string> ErrorAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Token);
        return ErrorCodes.Single(code => body.Contains(code, StringComparison.Ordinal));
    }

    private static async Task SetPhoneAsync(HttpClient client, Guid customerId, string phone)
    {
        var response = await client.PutAsJsonAsync(
            $"/api/customers/{customerId}", new CustomerRequest("Ravi", phone), GarageApiFactory.JsonOptions, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Token);
    }

    private sealed class FakeWhatsApp : ICustomerMessaging
    {
        public ConcurrentQueue<CustomerMessage> Sent { get; } = new();

        public bool IsEnabled { get; set; } = true;

        public CustomerMessageOutcome Outcome { get; set; } = CustomerMessageOutcome.Queued;

        public MessageDeliveryStatus? Status { get; set; }

        public bool StatusFails { get; set; }

        public bool Crashes { get; set; }

        public Task<CustomerMessageOutcome> SendAsync(CustomerMessage message, CancellationToken cancellationToken)
        {
            Sent.Enqueue(message);
            return Crashes ? throw new InvalidOperationException("Stopped here") : Task.FromResult(Outcome);
        }

        public Task<IReadOnlyList<MessageTemplate>> GetTemplatesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MessageTemplate>>(
            [
                new("garage_job_received", "en-US", "Text", 1, "UTILITY")
                {
                    Body = [new("1", "Text", 64), new("2", "Text", 64), new("3", "Text", 64), new("4", "Text", 64)],
                },
            ]);

        public Task<MessageDeliveryStatus?> GetStatusAsync(Guid messageId, CancellationToken cancellationToken) =>
            StatusFails ? throw new HttpRequestException("Messages is down") : Task.FromResult(Status);
    }
}
