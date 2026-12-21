using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Approvals;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Serilog.Events;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// The customer's answer: item by item with a required comment, first answer wins, replaced and answered links after
/// the identity check, what the page promises, the time-to-answer metric, logs, delivery and customer history.
/// </summary>
[Collection("Garage Integration")]
public sealed class ApprovalAnswerFlowIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private string Blob => azurite.ConnectionString;

    private const string Promise = "The final amount can be lower than this. It will not be higher unless we ask you again.";
    private static readonly string[] Items = ["Brake pads", "Disc skim", "Wiper blades", "Coolant", "Cabin filter"];

    [Fact]
    public async Task PartialAnswer_TwoApprovedThreeDeclined_NeedsEveryItemAndAComment_LeavesNothingInLogs()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "partial@g.in", "KL07PA0001", "p1@gmail.com");
        var lines = Items.Select((d, i) => (d, (long)(10_000 * (i + 1)))).ToArray();
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, lines);
        var ids = work.Lines.OrderBy(l => l.PlannedTotalPaise).Select(l => l.Id).ToArray();
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);

        await AssertStepTwoWordingAndRefusalsAsync(cust, path, cookie, ids);
        using var timings = new TimeToAnswerListener();
        var choices = ids.Select((id, i) => (id, i < 2 ? "approve" : "decline"));
        var answer = ApprovalPage.Answers(choices, "Zebra-comment only pads and skim", note: "Quokka-note call me first");
        Assert.Equal(HttpStatusCode.OK, (await ApprovalPage.PostFormAsync(cust, $"{path}/decision", cookie, answer)).StatusCode);

        await AssertTwoOfFiveApprovedAsync(owner.Client, job.Id);
        Assert.Contains(timings.Measurements, m => m.Seconds >= 0 && m.Decision == nameof(ApprovalDecision.PartlyApproved));
        await AssertSenderEmailedAsync(factory, job.JobNumber);

        // The identity answers VerifyAsync typed ("98470 12345") and the comment never reach the logs, which did run.
        Assert.NotEmpty(factory.LogSink.Events);
        AssertNotLogged(factory, "Zebra-comment", "Quokka-note", path[(path.LastIndexOf('/') + 1)..], "p1@gmail.com", "98470", "12345");
    }

    [Fact]
    public async Task StaffAnswerAgainstAnOpenRequest_RecordsTimeToAnswerUnderItsMethod()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "staff-metric@g.in", "KL07SM0001", "sm@gmail.com");
        var (_, work, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var timings = new TimeToAnswerListener();

        var recorded = await WorkCalls.RecordApprovalAsync(owner.Client, documentId, (work.Lines.Single().Id, false));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);

        Assert.Contains(timings.Measurements, m => m.Seconds >= 0
            && m.Decision == nameof(ApprovalDecision.Declined)
            && m.Method == nameof(ApprovalMethod.Phone));
    }

    /// <summary>The sender is emailed how the customer answered: counts, version and comment, no customer contact.</summary>
    private static async Task AssertSenderEmailedAsync(GarageApiFactory factory, string jobNumber)
    {
        var mail = await factory.EmailSender.WaitForApprovalDecisionAsync();
        Assert.Equal(("partial@g.in", jobNumber, 1), (mail.RecipientEmail, mail.JobNumber, mail.EstimateVersion));
        Assert.Equal((2, 5, "Zebra-comment only pads and skim"), (mail.ApprovedCount, mail.ItemCount, mail.CustomerComment));
    }

    private static async Task AssertTwoOfFiveApprovedAsync(HttpClient staff, Guid jobId)
    {
        var answered = await Stage5.GetWorkAsync(staff, jobId);
        var approval = Assert.Single(answered.Approvals);
        Assert.Equal(ApprovalDecision.PartlyApproved, approval.Decision);
        Assert.Equal(2, approval.Lines.Count(l => l.Decision == ApprovalLineDecision.Approved));
        Assert.Equal(3, approval.Lines.Count(l => l.Decision == ApprovalLineDecision.Declined));
        Assert.Equal(ApprovalRequestStatus.PartlyApproved, Assert.Single(answered.Requests).Status);
        var alerts = await ApprovalPage.AlertsAsync(staff);
        var alert = Assert.Single(alerts.Alerts, a => a.Kind == StaffAlertKind.ApprovalAnswered);
        Assert.Equal((2, 3), (alert.ApprovedCount, alert.DeclinedCount));
    }

    private static void AssertNotLogged(GarageApiFactory factory, params string[] secrets)
    {
        var logged = string.Join('\n', factory.LogSink.Events.Select(Render));
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, logged, StringComparison.Ordinal);
        }
    }

    /// <summary>Step 2 says "estimate", gives the rough total and the promise; unanswered items and no comment are refused.</summary>
    private static async Task AssertStepTwoWordingAndRefusalsAsync(HttpClient cust, string path, string cookie, Guid[] ids)
    {
        var page = await ApprovalPage.BodyAsync(await ApprovalPage.GetAsync(cust, path, cookie));
        Assert.Contains("Estimate · This is not an invoice", page, StringComparison.Ordinal);
        Assert.Contains(Promise, page, StringComparison.Ordinal);
        Assert.Contains("₹1,500", page, StringComparison.Ordinal);

        var fourOnly = ApprovalPage.Answers(ids.Take(4).Select(id => (id, "approve")), "All good");
        var missing = await ApprovalPage.DecideAsync(cust, path, cookie, fourOnly);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("Choose approve or decline for every item.", await ApprovalPage.BodyAsync(missing), StringComparison.Ordinal);
        var blankComment = ApprovalPage.Answers(ids.Select(id => (id, "approve")), " ");
        var noComment = await ApprovalPage.DecideAsync(cust, path, cookie, blankComment);
        Assert.Equal(HttpStatusCode.BadRequest, noComment.StatusCode);
        var noCommentHtml = await ApprovalPage.BodyAsync(noComment);
        Assert.Contains("Please write a comment of at least 5 characters.", noCommentHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoBrowsersAnswerAtOnce_ExactlyOneWins()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "race@g.in", "KL07RC0001", "r1@gmail.com");
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var phone = factory.CreateClient();
        using var laptop = factory.CreateClient();
        var phoneCookie = await ApprovalPage.VerifyAsync(phone, path, job.JobNumber);
        var laptopCookie = await ApprovalPage.VerifyAsync(laptop, path, job.JobNumber);
        var id = work.Lines.Single().Id;

        // Both posts wait at one gate, so they really leave together rather than one after the other.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> AnswerAsync(HttpClient client, string cookie, string decision, string comment)
        {
            await gate.Task;
            return await ApprovalPage.PostFormAsync(client, $"{path}/decision", cookie, ApprovalPage.Answers([(id, decision)], comment));
        }

        var both = Task.WhenAll(
            Task.Run(() => AnswerAsync(phone, phoneCookie, "approve", "Go ahead please")),
            Task.Run(() => AnswerAsync(laptop, laptopCookie, "decline", "No thank you")));
        gate.SetResult();
        var results = await both;

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Approvals);
    }

    [Fact]
    public async Task ReplacedAndAnsweredLinks_AskForIdentityFirst_ThenSayReplacedOrShowTheAnswers()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "replaced@g.in", "KL07RP0001", "r2@gmail.com");
        var (v1Path, _, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var (v2Path, v2Work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Disc skim", 40_000));
        using var cust = factory.CreateClient();

        var before = await cust.GetAsync(v1Path);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var beforeHtml = await before.Content.ReadAsStringAsync();
        Assert.Contains("name=\"phoneDigits\"", beforeHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("replaced", beforeHtml, StringComparison.OrdinalIgnoreCase);

        var replaced = await ApprovalPage.PostFormAsync(cust, $"{v1Path}/verify", null, ApprovalPage.Identity(job.JobNumber));
        Assert.Equal(HttpStatusCode.Gone, replaced.StatusCode);
        Assert.Contains("This estimate has been replaced", await replaced.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var cookie = await ApprovalPage.VerifyAsync(cust, v2Path, job.JobNumber);
        var ids = v2Work.Lines.Where(l => l.Status == LineApprovalStatus.NeedsApproval).Select(l => (l.Id, "approve"));
        var decided = await ApprovalPage.DecideAsync(cust, v2Path, cookie, ApprovalPage.Answers(ids, "Go ahead please"));
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);

        using var other = factory.CreateClient();
        var answeredBefore = await (await other.GetAsync(v2Path)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Disc skim", answeredBefore, StringComparison.Ordinal);
        var answered = await ApprovalPage.PostFormAsync(other, $"{v2Path}/verify", null, ApprovalPage.Identity(job.JobNumber));
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        var answeredHtml = await answered.Content.ReadAsStringAsync();
        Assert.Contains("Your answer has been sent", answeredHtml, StringComparison.Ordinal);
        Assert.Contains("Disc skim", answeredHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReasonEditedAfterSending_TheCustomerStillSeesTheFrozenReason()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "reason@g.in", "KL07RE0001", "r3@gmail.com");
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var line = work.Lines.Single();
        Assert.Equal([line.Id], work.Estimates[0].ApprovalLineIds);
        var edit = await owner.Client.PatchAsJsonAsync(
            $"/api/jobs/{job.Id}/lines/{line.Id}",
            new JobLineRequest(
                work.Revision,
                line.Kind,
                line.Description,
                "Edited-reason-later",
                line.ImpactIfNotDone,
                line.Unit,
                "1",
                180_000),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);

        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var page = await (await ApprovalPage.GetAsync(cust, path, cookie)).Content.ReadAsStringAsync();
        Assert.Contains("Needed for Brake pads", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Edited-reason-later", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delivery_CancelsTheOpenRequest_AndStartsTheShareLinkCountdown()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "deliver@g.in", "KL07DL0001", "d1@gmail.com");
        var (v1Path, v1Work, v1Doc) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, v1Path, job.JobNumber);
        var first = ApprovalPage.Answers([(v1Work.Lines.Single().Id, "approve")], "Go ahead please");
        Assert.Equal(HttpStatusCode.OK, (await ApprovalPage.PostFormAsync(cust, $"{v1Path}/decision", cookie, first)).StatusCode);
        var used = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/lines/{v1Work.Lines.Single().Id}/entries",
            new WorkEntryRequest(Guid.NewGuid(), "1"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        var link = await owner.Client.PostAsJsonAsync(
            $"/api/documents/{v1Doc}/links",
            new CreateDocumentLinkRequest("d1@gmail.com", 30, DeleteAfterDeliveryDays: 7),
            GarageApiFactory.JsonOptions);
        Assert.True(link.IsSuccessStatusCode, $"link creation returned {(int)link.StatusCode}");

        var (v2Path, _, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Disc skim", 40_000));
        var work = await Stage5.GetWorkAsync(owner.Client, job.Id);
        var completed = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/completion",
            new CompleteJobRequest(work.Revision, Guid.NewGuid()),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
        work = await Stage5.GetWorkAsync(owner.Client, job.Id);
        var delivered = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/delivery",
            new DeliverJobRequest(work.Revision),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);

        work = await Stage5.GetWorkAsync(owner.Client, job.Id);
        Assert.Null(work.OpenRequest);
        Assert.Contains(work.Requests, r => r.Status == ApprovalRequestStatus.Cancelled);
        Assert.Equal(HttpStatusCode.NotFound, (await cust.GetAsync(v2Path)).StatusCode);
        var (expiresAt, deliveredAt) = await LinkEndAsync(db, job.Id);
        Assert.Equal(deliveredAt.AddDays(7), expiresAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task MovingAVehicle_IsRecordedOnBothCustomersAndTheirOpenJobs()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "move@g.in", "KL07MV0001", "m1@gmail.com");
        var (newOwner, _, otherJob) = await ApprovalPage.OpenJobAsync(owner.Client, "KL07MV0002", "m2@gmail.com");

        var moved = await owner.Client.PatchAsJsonAsync(
            $"/api/vehicles/{job.VehicleId}",
            new VehicleRequest(newOwner.Id, "KL07MV0001"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var outHistory = await HistoryAsync(owner.Client, job.Id);
        var movedOut = Assert.Single(outHistory, e => e.Kind == JobEventKind.CustomerChanged);
        Assert.Contains(movedOut.Changes, c => c.Field == "vehicleMovedOut" && c.From == "KL07MV0001");
        var inHistory = await HistoryAsync(owner.Client, otherJob.Id);
        var movedIn = Assert.Single(inHistory, e => e.Kind == JobEventKind.CustomerChanged);
        Assert.Contains(movedIn.Changes, c => c.Field == "vehicleMovedIn" && c.To == "KL07MV0001");
        Assert.All([movedOut, movedIn], e => Assert.Equal(owner.MemberId, e.MemberId));
    }

    [Fact]
    public async Task MechanicResend_AlertsTheAdvisersAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, _) = await Stage5.SetupJobAsync(factory, "mech@g.in", "KL07MC0001", "c1@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Mech", "mech-resend@g.in", WorkshopRole.Mechanic);
        var customer = await GarageActors.CreateCustomerAsync(owner.Client, "Asha", Stage5.CustomerPhone);
        await owner.Client.PutAsJsonAsync(
            $"/api/customers/{customer.Id}",
            new { name = "Asha", phone = Stage5.CustomerPhone, email = "asha@gmail.com" },
            GarageApiFactory.JsonOptions);
        var vehicle = await GarageActors.CreateVehicleAsync(owner.Client, customer.Id, "KL07MC0002");
        var job = await GarageActors.ReadAsync<JobDetailDto>(await owner.Client.PostAsJsonAsync(
            "/api/jobs",
            GarageActors.OpenRequest(customer, vehicle, mechanic.MemberId),
            GarageApiFactory.JsonOptions));

        var (_, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, mechanic.Client, job.Id, ("Brake pads", 180_000));
        Assert.Single((await ApprovalPage.AlertsAsync(owner.Client)).Alerts, a => a.Kind == StaffAlertKind.ApprovalSentByMechanic);
        var resend = await mechanic.Client.PostAsync($"/api/approval-requests/{work.Requests.Single().Id}/resend", null);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        await factory.EmailSender.WaitForApprovalRequestAsync();
        Assert.Equal(2, (await ApprovalPage.AlertsAsync(owner.Client)).Alerts.Count(a => a.Kind == StaffAlertKind.ApprovalSentByMechanic));
    }

    private static async Task<IReadOnlyList<JobEventDto>> HistoryAsync(HttpClient staff, Guid jobId) =>
        await GarageActors.ReadAsync<IReadOnlyList<JobEventDto>>(await staff.GetAsync($"/api/jobs/{jobId}/history"));

    private static async Task<(DateTimeOffset ExpiresAt, DateTimeOffset DeliveredAt)> LinkEndAsync(ClonedGarageDatabase db, Guid jobId)
    {
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT l.ends_at, j.closed_at FROM document_links l JOIN jobs j ON j.id = l.job_id WHERE l.job_id = @job",
            migrator);
        cmd.Parameters.AddWithValue("job", jobId);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetFieldValue<DateTimeOffset>(0), reader.GetFieldValue<DateTimeOffset>(1));
    }

    private static string Render(LogEvent e) =>
        e.RenderMessage(CultureInfo.InvariantCulture) + " " + string.Join(' ', e.Properties.Select(p => p.Value.ToString()));

    /// <summary>Listens to the approval time-to-answer histogram while the test runs.</summary>
    private sealed class TimeToAnswerListener : IDisposable
    {
        private readonly MeterListener _listener = new();

        public TimeToAnswerListener()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == ApprovalMetrics.MeterName && instrument.Name == ApprovalMetrics.TimeToAnswerInstrument)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
            {
                var all = tags.ToArray();
                var decision = all.FirstOrDefault(t => t.Key == "approval.decision").Value?.ToString();
                var method = all.FirstOrDefault(t => t.Key == "approval.method").Value?.ToString();
                Measurements.Add((value, decision, method));
            });
            _listener.Start();
        }

        public ConcurrentBag<(double Seconds, string? Decision, string? Method)> Measurements { get; } = [];

        public void Dispose() => _listener.Dispose();
    }
}
