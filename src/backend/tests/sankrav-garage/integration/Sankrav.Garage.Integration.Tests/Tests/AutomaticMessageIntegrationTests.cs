using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Messages.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Application.Features.Work.Handlers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using static Sankrav.Garage.Integration.Tests.Tests.JobMessageIntegrationTests;
using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>The server sends the customer's messages by itself when the job changes, whichever app changed it.</summary>
[Collection("Garage Integration")]
public sealed partial class AutomaticMessageIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private static readonly DateOnly First = new(2099, 3, 1);
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(5);

    private readonly MutableTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly FakeWhatsApp _whatsApp = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpeningAJob_SendsOneMessage_AlsoWhenThePhoneRepeatsTheRequest()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "auto-open@g.in", new string('W', 90));
        var customer = await GarageActors.CreateCustomerAsync(owner.Client, "Ravi", "90000 11111");
        var vehicle = await GarageActors.CreateVehicleAsync(owner.Client, customer.Id, "MH12AB1234");
        var request = GarageActors.OpenRequest(customer, vehicle);

        var opened = await owner.Client.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions, Token);
        var job = await GarageActors.ReadAsync<JobDetailDto>(opened);
        await owner.Client.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions, Token);
        await DispatchAsync(factory);
        await DispatchAsync(factory);

        var sent = Assert.Single(_whatsApp.Sent);
        Assert.Equal(("garage_job_received", "+919000011111"), (sent.TemplateKey, sent.PhoneNumber));
        // Garage allows a longer workshop name than the template does.
        Assert.Equal(new string('W', 63) + "…", sent.Body[0].Value);
        var view = await ListAsync(owner.Client, job.Id);
        Assert.Equal((JobMessageKind.JobReceived, JobMessageBlock.AlreadySent), Only(view.Options));
        Assert.Null(Assert.Single(view.Messages).StoppableUntil);
    }

    [Fact]
    public async Task ALaterDate_IsToldAfterTheWait_OnceForEachNewDay()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-delay@g.in");

        await MoveAsync(client, jobId, First.AddDays(2));
        await DispatchAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));
        Assert.Equal(_clock.GetUtcNow() + Wait, Waiting(await ListAsync(client, jobId)).StoppableUntil!.Value, TimeSpan.FromSeconds(1));
        await PassAsync(factory);
        Assert.Equal(["MH12AB1234", "Apex Motors", "3 March 2099", "+919876543210"], Values(Assert.Single(Sent("garage_job_delayed"))));

        // Back and forth between days the customer already knows says nothing new.
        await MoveAsync(client, jobId, First);
        await MoveAsync(client, jobId, First.AddDays(2));
        await PassAsync(factory);
        Assert.Single(Sent("garage_job_delayed"));

        await MoveAsync(client, jobId, First.AddDays(5));
        await PassAsync(factory);
        Assert.Equal("6 March 2099", Values(Sent("garage_job_delayed").Last())[2]);
        Assert.Equal(2, Sent("garage_job_delayed").Length);
    }

    [Fact]
    public async Task ADateCorrectedDuringTheWait_TellsOnlyTheFinalDay_OrNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-correct@g.in");

        await MoveAsync(client, jobId, First.AddDays(30));
        await MoveAsync(client, jobId, First.AddDays(3));
        Assert.Single((await ListAsync(client, jobId)).Messages, m => m.Kind == JobMessageKind.JobDelayed);
        await PassAsync(factory);
        Assert.Equal("4 March 2099", Values(Assert.Single(Sent("garage_job_delayed")))[2]);

        await MoveAsync(client, jobId, First.AddDays(40));
        await MoveAsync(client, jobId, First.AddDays(3));
        await PassAsync(factory);
        Assert.Single(Sent("garage_job_delayed"));
        Assert.DoesNotContain((await ListAsync(client, jobId)).Messages, m => m.Status == JobMessageStatus.Stopped);
    }

    [Fact]
    public async Task AFirstDateAnEarlierDateOrAPastDate_SaysNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-nodelay@g.in");

        await MoveAsync(client, jobId, First.AddDays(-1));
        await MoveAsync(client, jobId, null);
        await MoveAsync(client, jobId, First);
        await MoveAsync(client, jobId, new DateOnly(2020, 1, 1));
        await MoveAsync(client, jobId, new DateOnly(2020, 1, 2));
        await PassAsync(factory);

        Assert.Empty(Sent("garage_job_delayed"));
        Assert.Single((await ListAsync(client, jobId)).Options);
    }

    [Fact]
    public async Task ACompletedJob_TellsThatTheVehicleIsReady_AndDropsAnUnsentDelay()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-ready@g.in");
        await DoApprovedWorkAsync(client, jobId);
        await MoveAsync(client, jobId, First.AddDays(2));

        await CompleteAsync(client, jobId);
        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));
        Assert.Equal(["MH12AB1234", "Apex Motors", "+919876543210"], Values(Assert.Single(Sent("garage_vehicle_ready"))));

        // Completed again after a correction: the customer already knows.
        await ChangeStatusAsync(client, jobId, JobWorkStatus.InProgress);
        await CompleteAsync(client, jobId);
        await PassAsync(factory);
        Assert.Single(Sent("garage_vehicle_ready"));
    }

    [Fact]
    public async Task ACancelledJob_CanStillBeKeptQuiet_UntilTheMessageLeaves()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var (client, jobId) = await JobWithDateAsync(factory, "auto-cancel@g.in");
        await DispatchAsync(factory);
        await MoveAsync(client, jobId, First.AddDays(2));
        await ChangeStatusAsync(client, jobId, JobWorkStatus.Cancelled);

        var message = Waiting(await ListAsync(client, jobId));
        Assert.Equal(JobMessageKind.JobCancelled, message.Kind);
        for (var press = 0; press < 2; press++)
        {
            var stopped = await StopAsync(client, jobId, message.Id);
            Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
            var view = await GarageActors.ReadAsync<JobMessagesDto>(stopped);
            Assert.Equal(JobMessageStatus.Stopped, view.Messages.Single(m => m.Id == message.Id).Status);
        }

        // The version before this one can still read the row.
        Assert.Equal(1L, await ApprovalSql.CountAsync(
            db, "SELECT count(*) FROM job_messages WHERE kind = 'JobReceived' AND status = 'Failed' AND subject = 'JobCancelled'"));

        await PassAsync(factory);
        Assert.Empty(Sent("garage_job_delayed"));
        Assert.Empty(Sent("garage_job_cancelled"));

        // Staff change their mind: the button sends it at once.
        var key = (await ListAsync(client, jobId)).RecipientKey!;
        var request = new SendJobMessageRequest(Guid.NewGuid(), JobMessageKind.JobCancelled, key);
        var pressed = await client.PostAsJsonAsync($"/api/jobs/{jobId}/messages", request, GarageApiFactory.JsonOptions, Token);
        Assert.Equal(HttpStatusCode.Accepted, pressed.StatusCode);
        await DispatchAsync(factory);
        Assert.Single(Sent("garage_job_cancelled"));
        var late = await StopAsync(client, jobId, request.MessageId);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("Message.TooLateToStop", await WorkCalls.ErrorCodeAsync(late));
    }

    [Fact]
    public async Task OnlyTheDeskOfTheSameWorkshop_CanStopAMessage()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "auto-stop@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "MH12AB1234");
        var mechanic = await actors.AddStaffAsync(owner, "Manu", "auto-stop-m@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        await ChangeStatusAsync(owner.Client, job.Id, JobWorkStatus.Cancelled);
        var message = Waiting(await ListAsync(owner.Client, job.Id));
        var other = await actors.CreateOwnerWithWorkshopAsync("Other", "auto-stop-b@g.in", "Other Garage");

        Assert.Equal(HttpStatusCode.Forbidden, (await StopAsync(mechanic.Client, job.Id, message.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await StopAsync(other.Client, job.Id, message.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await StopAsync(owner.Client, job.Id, Guid.NewGuid())).StatusCode);
        Assert.Equal(JobMessageStatus.Waiting, Waiting(await ListAsync(owner.Client, job.Id)).Status);
    }

    [Fact]
    public async Task WithoutConsent_NothingIsSent_AndTheScreenSaysWhy_UntilTheCustomerAgrees()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "auto-consent@g.in", "Apex Motors");
        var customer = await GarageActors.CreateCustomerAsync(owner.Client, "Ravi", "90000 11111", false);
        var jobId = await OpenAsync(owner.Client, customer);
        await MoveAsync(owner.Client, jobId, First.AddDays(2));
        await PassAsync(factory);

        Assert.Empty(_whatsApp.Sent);
        var view = await ListAsync(owner.Client, jobId);
        Assert.Empty(view.Messages);
        Assert.Equal([JobMessageKind.JobReceived, JobMessageKind.JobDelayed], view.Options.Select(o => o.Kind));
        Assert.All(view.Options, o => Assert.Equal(JobMessageBlock.ConsentDeclined, o.Blocked));

        await owner.Client.PutAsJsonAsync(
            $"/api/customers/{customer.Id}",
            new CustomerRequest("Ravi", "90000 11111", MessagesAllowed: true),
            GarageApiFactory.JsonOptions,
            Token);
        view = await ListAsync(owner.Client, jobId);
        Assert.All(view.Options, o => Assert.Null(o.Blocked));
        await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/messages",
            new SendJobMessageRequest(Guid.NewGuid(), JobMessageKind.JobDelayed, view.RecipientKey!),
            GarageApiFactory.JsonOptions,
            Token);
        await DispatchAsync(factory);
        Assert.Equal("3 March 2099", Values(Assert.Single(_whatsApp.Sent))[2]);
    }

    /// <summary>The customer is at the desk: a broken message table must not stop the workshop.</summary>
    [Fact]
    public async Task WhenAMessageCannotBeSaved_TheJobIsStillOpenedChangedAndCancelled()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        await ApprovalSql.ExecAsync(db, "ALTER TABLE job_messages ADD CONSTRAINT nothing_fits CHECK (false) NOT VALID");
        var (client, jobId) = await JobWithDateAsync(factory, "auto-broken@g.in");

        await MoveAsync(client, jobId, First.AddDays(2));
        await ChangeStatusAsync(client, jobId, JobWorkStatus.Cancelled);

        var job = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{jobId}", Token));
        Assert.Equal((JobWorkStatus.Cancelled, First.AddDays(2)), (job.WorkStatus, job.ExpectedHandover));
        Assert.Equal(0L, await ApprovalSql.CountAsync(
            db, "SELECT count(*) FROM job_events WHERE kind = 'CustomerMessageRequested'"));
    }

    [Fact]
    public async Task AnEstimate_GoesByWhatsApp_WithoutAnEmail_AndItsPrivateLinkIsNeverSaved()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        _whatsApp.Status = new MessageDeliveryStatus("Accepted", null, 1, false);
        await using var factory = await StartAsync(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "auto-estimate@g.in");

        var work = await SendEstimateAsync(owner.Client, job.Id);

        Assert.True(work.CustomerGetsWhatsApp);
        Assert.False(work.CustomerHasEmail);
        var request = Assert.Single(work.Requests);
        Assert.Equal(("+91 •••••• 1111", true), (request.RecipientEmailMasked, request.CanResend));
        var sent = await EstimateMessageAsync();
        Assert.Equal(["Apex Motors", "MH12AB1234", "+919876543210"], Values(sent));
        var path = Assert.Single(sent.Buttons).Value;
        Assert.Matches("^a/[A-Za-z0-9_-]{43}$", path);
        using var customer = factory.CreateClient();
        await ApprovalPage.VerifyAsync(customer, "/" + path, job.JobNumber, "90000 11111");
        Assert.Empty(factory.EmailSender.ApprovalRequests);
        Assert.Equal(0L, await ApprovalSql.CountAsync(
            db, $"SELECT count(*) FROM job_messages m WHERE m::text LIKE '%{path[2..]}%'"));
        Assert.DoesNotContain(
            factory.LogSink.Events,
            e => e.RenderMessage(CultureInfo.InvariantCulture).Contains(path[2..], StringComparison.Ordinal));
        Assert.Equal(DocumentCodeEmailStatus.Sent, await FinalStatusAsync(owner.Client, job.Id));
    }

    [Theory]
    [InlineData("ravi@example.com", DocumentCodeEmailStatus.Sent)]
    [InlineData(null, DocumentCodeEmailStatus.Failed)]
    public async Task WhenWhatsAppRefusesAnEstimate_TheSameLinkGoesByEmail_OrStaffSeeThatItFailed(
        string? email, DocumentCodeEmailStatus expected)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        _whatsApp.Status = new MessageDeliveryStatus("Rejected", null, 1, false);
        await using var factory = await StartAsync(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "auto-fallback@g.in");
        await owner.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new CustomerRequest("Ravi", "90000 11111", email, MessagesAllowed: true),
            GarageApiFactory.JsonOptions,
            Token);

        await SendEstimateAsync(owner.Client, job.Id, "hi-IN");

        var path = Assert.Single((await EstimateMessageAsync()).Buttons).Value;
        if (email is not null)
        {
            var mail = await factory.EmailSender.WaitForApprovalRequestAsync(timeoutMs: 20000);
            // Messages are in English, also for an estimate in another language.
            Assert.Equal((email, "en-IN"), (mail.RecipientEmail, mail.Language));
            Assert.EndsWith("/" + path, mail.ApprovalUrl, StringComparison.Ordinal);
        }

        Assert.Equal(expected, await FinalStatusAsync(owner.Client, job.Id));
        var request = Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests);
        Assert.Equal(email is null ? "+91 •••••• 1111" : "r•••@e•••.com", request.RecipientEmailMasked);
    }

    [Fact]
    public async Task ACustomerWithoutWhatsAppOrEmail_CannotBeSentAnEstimate()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = await StartAsync(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "auto-none@g.in", "Apex Motors");
        var customer = await GarageActors.CreateCustomerAsync(owner.Client, "Ravi", "90000 11111", false);
        var jobId = await OpenAsync(owner.Client, customer);
        var documentId = await EstimateAsync(owner.Client, jobId);

        var refused = await owner.Client.PostAsync($"/api/estimates/{documentId}/approval-requests", null, Token);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Approval.CustomerEmailRequired", await refused.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.False((await Stage5.GetWorkAsync(owner.Client, jobId)).CustomerGetsWhatsApp);
    }

    private async Task<GarageApiFactory> StartAsync(ClonedGarageDatabase db)
    {
        var factory = Factory(db, _whatsApp, _clock, azurite.ConnectionString);
        await PublishTemplateAsync(factory, _whatsApp);
        return factory;
    }

    private async Task PassAsync(GarageApiFactory factory)
    {
        _clock.Advance(Wait);
        await DispatchAsync(factory);
    }

    private CustomerMessage[] Sent(string template) => [.. _whatsApp.Sent.Where(m => m.TemplateKey == template)];

    private static string[] Values(CustomerMessage message) => [.. message.Body.Select(f => f.Value)];

    private static (JobMessageKind Kind, JobMessageBlock? Blocked) Only(IReadOnlyList<JobMessageOptionDto> options)
    {
        var option = Assert.Single(options);
        return (option.Kind, option.Blocked);
    }

    private static JobMessageDto Waiting(JobMessagesDto view) => Assert.Single(view.Messages, m => m.StoppableUntil is not null);

    private static async Task<(HttpClient Client, Guid JobId)> JobWithDateAsync(GarageApiFactory factory, string email)
    {
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", email, "Apex Motors");
        return (owner.Client, await OpenAsync(owner.Client, await GarageActors.CreateCustomerAsync(owner.Client, "Ravi", "90000 11111")));
    }

    private static async Task<Guid> OpenAsync(HttpClient client, CustomerDto customer)
    {
        var vehicle = await GarageActors.CreateVehicleAsync(client, customer.Id, "MH12AB1234");
        var request = GarageActors.OpenRequest(customer, vehicle) with { ExpectedHandover = First };
        var opened = await client.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions, Token);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        return (await GarageActors.ReadAsync<JobDetailDto>(opened)).Id;
    }

    private async Task MoveAsync(HttpClient client, Guid jobId, DateOnly? date)
    {
        // The job's history is read in the order of time.
        _clock.Advance(TimeSpan.FromSeconds(1));
        var job = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{jobId}", Token));
        var changed = await client.PatchAsJsonAsync(
            $"/api/jobs/{jobId}/intake",
            new ChangeJobIntakeRequest(job.Revision, job.Intake, date),
            GarageApiFactory.JsonOptions,
            Token);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    private static async Task ChangeStatusAsync(HttpClient client, Guid jobId, JobWorkStatus status)
    {
        var job = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{jobId}", Token));
        var changed = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/status", new ChangeJobStatusRequest(job.Revision, status), GarageApiFactory.JsonOptions, Token);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    private static async Task DoApprovedWorkAsync(HttpClient client, Guid jobId)
    {
        var documentId = await EstimateAsync(client, jobId);
        var line = Assert.Single((await Stage5.GetWorkAsync(client, jobId)).Lines).Id;
        Assert.Equal(HttpStatusCode.OK, (await WorkCalls.RecordApprovalAsync(client, documentId, (line, true))).StatusCode);
        var done = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/lines/{line}/entries", new WorkEntryRequest(Guid.NewGuid(), "1"), GarageApiFactory.JsonOptions, Token);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
    }

    private static async Task CompleteAsync(HttpClient client, Guid jobId)
    {
        var job = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{jobId}", Token));
        var completed = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/completion", new CompleteJobRequest(job.Revision, Guid.NewGuid()), GarageApiFactory.JsonOptions, Token);
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
    }

    private static Task<HttpResponseMessage> StopAsync(HttpClient client, Guid jobId, Guid messageId) =>
        client.PostAsync($"/api/jobs/{jobId}/messages/{messageId}/stop", null, Token);

    private static async Task<Guid> EstimateAsync(HttpClient client, Guid jobId, string language = "en-IN")
    {
        var work = await Stage5.GetWorkAsync(client, jobId);
        work = await Stage5.AddLineAsync(
            client, jobId, work.Revision, Stage5.Line(JobLineKind.Part, "Brake pads", "set", "1", 10_000));
        var created = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/estimates",
            new CreateEstimateRequest(work.Revision, Guid.NewGuid(), language),
            GarageApiFactory.JsonOptions,
            Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await GarageActors.ReadAsync<WorkDocumentResult>(created)).Document.Id;
    }

    private static async Task<Application.Features.Work.Contracts.JobWorkDto> SendEstimateAsync(
        HttpClient client, Guid jobId, string language = "en-IN")
    {
        var documentId = await EstimateAsync(client, jobId, language);
        var sent = await client.PostAsync($"/api/estimates/{documentId}/approval-requests", null, Token);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        return await Stage5.GetWorkAsync(client, jobId);
    }

    private async Task<CustomerMessage> EstimateMessageAsync()
    {
        for (var attempt = 0; attempt < 100 && Sent("garage_estimate_ready").Length == 0; attempt++)
        {
            await Task.Delay(100, Token);
        }

        return Assert.Single(Sent("garage_estimate_ready"));
    }

    /// <summary>The first status check comes five seconds after the message is handed over.</summary>
    private static async Task<DocumentCodeEmailStatus> FinalStatusAsync(HttpClient client, Guid jobId)
    {
        for (var attempt = 0; attempt < 80; attempt++)
        {
            var status = Assert.Single((await Stage5.GetWorkAsync(client, jobId)).Requests).EmailStatus;
            if (status != DocumentCodeEmailStatus.Queued)
            {
                return status;
            }

            await Task.Delay(250, Token);
        }

        return DocumentCodeEmailStatus.Queued;
    }
}
