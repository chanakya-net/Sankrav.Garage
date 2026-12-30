using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Application.Features.Work.Handlers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Notifications;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Stage 5 end to end: the worked example from the design (Rs 2,900, then Rs 3,250, then Rs 2,950 with a reason),
/// online approval through the customer's page, and delivery.
/// </summary>
[Collection("Garage Integration")]
public sealed class EstimatesWorkAndHandoverIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    internal const string CustomerPhone = "+91 98470 12345";

    [Fact]
    public async Task WorkedExample_TwoEstimatesApprovedOnline_CompletionExplainsReduction_ThenDelivery()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "work-owner1@g.in", "KL07WK0001", "ravi.work@gmail.com");
        var client = owner.Client;
        await MarkWaitingForApprovalAsync(client, job);
        var work = await GetWorkAsync(client, job.Id);
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Part, "Engine oil", "L", "4", 60_000));
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Labour, "Service labour", "job", "1", 50_000));
        Assert.Equal(290_000, work.PlannedTotalPaise);
        Assert.Equal(JobApprovalState.WaitingForApproval, work.ApprovalState);

        var v1 = await CreateEstimateAsync(client, job.Id, work.Revision);
        Assert.Equal(1, v1.Document.Version);
        Assert.Equal(290_000, v1.Document.Estimate!.TotalPaise);
        var path1 = await SendForApprovalAsync(factory, client, v1.Document.Id);
        work = await ApproveOnlineAsync(factory, client, job, path1);
        await AssertDelayClearedAsync(client, job);
        Assert.Equal(290_000, work.ApprovedTotalPaise);
        Assert.Equal(JobApprovalState.None, work.ApprovalState);

        // Tuesday: a torn filter adds Rs 350; v2 asks only about the filter. Approved total becomes Rs 3,250.
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Part, "Oil filter", "pc", "1", 35_000));
        var v2 = await CreateEstimateAsync(client, job.Id, work.Revision);
        Assert.Equal(2, v2.Document.Version);
        Assert.Equal(325_000, v2.Document.Estimate!.TotalPaise);
        Assert.Equal(290_000, v2.Document.Estimate.ApprovedBeforePaise);
        Assert.Equal(35_000, v2.Document.Estimate.NeedsApprovalPaise);
        var path2 = await SendForApprovalAsync(factory, client, v2.Document.Id);
        work = await ApproveOnlineAsync(factory, client, job, path2);
        Assert.Equal(325_000, work.ApprovedTotalPaise);

        // Wednesday: 3.5 L of oil used. The summary is Rs 2,950 and must say why it differs.
        foreach (var (description, quantity) in new[] { ("Engine oil", "3.5"), ("Oil filter", "1"), ("Service labour", "1") })
        {
            var line = work.Lines.Single(l => l.Description == description);
            work = await RecordUsedAsync(client, job.Id, line.Id, quantity);
        }

        Assert.Equal(295_000, work.ActualTotalPaise);
        var noReason = await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/completion",
            new CompleteJobRequest(work.Revision, Guid.NewGuid()),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var completed = await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/completion",
            new CompleteJobRequest(work.Revision, Guid.NewGuid(), DifferenceReason: "Less oil needed", ExternalBillNumber: "INV-77"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
        var completion = await GarageActors.ReadAsync<WorkDocumentResult>(completed);
        Assert.Equal(295_000, completion.Document.Completion!.TotalPaise);
        Assert.Equal(JobWorkStatus.WorkComplete, completion.Work.WorkStatus);

        // Handover uses the frozen summary. A changed bill requires reopening and completing again first.
        var changed = await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/delivery",
            new DeliverJobRequest(completion.Work.Revision, "INV-78"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.False(completion.Work.Permissions.CanEditLines);
        Assert.True(completion.Work.Permissions.CanCompleteAndDeliver);

        var delivered = await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/delivery",
            new DeliverJobRequest(completion.Work.Revision, "INV-77"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
        var handedOver = await GarageActors.ReadAsync<JobWorkDto>(delivered);
        Assert.Equal(JobWorkStatus.Delivered, handedOver.WorkStatus);
        Assert.Equal("INV-77", handedOver.Handover.ExternalBillNumber);
        Assert.Equal(1, handedOver.Handover.LatestCompletionVersion);
        Assert.False(handedOver.Permissions.CanEditLines);
    }

    [Fact]
    public async Task ApprovalPage_RefusesStaffBrowser_LocksAfterFiveWrongChecks_AndFirstAnswerIsFinal()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await SetupJobAsync(factory, "work-owner2@g.in", "KL07WK0002", "meera.work@gmail.com");
        var client = owner.Client;
        var work = await GetWorkAsync(client, job.Id);
        work = await AddLineAsync(client, job.Id, work.Revision, Line(JobLineKind.Part, "Brake pads", "set", "1", 180_000));
        var estimate = await CreateEstimateAsync(client, job.Id, work.Revision);

        var sendResponse = await client.PostAsync($"/api/estimates/{estimate.Document.Id}/approval-requests", null);
        Assert.Equal(HttpStatusCode.OK, sendResponse.StatusCode);
        var sendBody = await sendResponse.Content.ReadAsStringAsync();
        var mail = await factory.EmailSender.WaitForApprovalRequestAsync();
        var path = new Uri(mail.ApprovalUrl).AbsolutePath;
        var token = path[(path.LastIndexOf('/') + 1)..];
        Assert.DoesNotContain(token, sendBody, StringComparison.Ordinal);
        AssertEmailOmitsJobNumber(mail, job.JobNumber);

        await AssertStaffRefusedAndIdentityFirstAsync(factory, path);
        using var cust = factory.CreateClient();

        var cookie = await VerifyAsync(cust, path, job.JobNumber, "98470 12345");
        var lineId = work.Lines.Single().Id;
        var first = await PostFormAsync(cust, $"{path}/decision", cookie, Decision(lineId, "approve", "Please go ahead"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var second = await PostFormAsync(cust, $"{path}/decision", cookie, Decision(lineId, "decline", "Changed my mind"));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var answered = await GetWorkAsync(client, job.Id);
        var approval = Assert.Single(answered.Approvals);
        Assert.Equal(ApprovalDecision.Approved, approval.Decision);
        Assert.Equal(ApprovalMethod.OnlineLink, approval.Method);

        await AssertLocksAfterFiveWrongChecksAsync(factory, client, job, answered.Revision);
    }

    /// <summary>The rendered approval email (subject and body as sent) names the vehicle but never the job card number.</summary>
    private static void AssertEmailOmitsJobNumber(ApprovalRequestEmailMessage mail, string jobNumber)
    {
        var (subject, body) = MailKitAuthEmailSender.ComposeApprovalRequest(mail);
        Assert.Contains("KL07WK0002", subject, StringComparison.Ordinal);
        Assert.Contains("KL07WK0002", body, StringComparison.Ordinal);
        var words = $"{subject}\n{body.Replace(mail.ApprovalUrl, string.Empty, StringComparison.Ordinal)}"
            .Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', ',', ':', ';', '(', ')'));
        Assert.DoesNotContain(words, w => w == jobNumber || w == "#" + jobNumber);
    }

    private static async Task AssertStaffRefusedAndIdentityFirstAsync(GarageApiFactory factory, string path)
    {
        using var staffBrowser = factory.CreateClient();
        using var staffGet = new HttpRequestMessage(HttpMethod.Get, path);
        staffGet.Headers.Add("Cookie", PublicApprovalsController.StaffMarkerCookieName + "=1");
        Assert.Equal(HttpStatusCode.Forbidden, (await staffBrowser.SendAsync(staffGet)).StatusCode);

        using var cust = factory.CreateClient();
        var identity = await cust.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, identity.StatusCode);
        Assert.Equal("no-store", identity.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("Brake pads", await identity.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>A fresh request: five wrong checks lock it, the right details no longer open it, and staff are told.</summary>
    private static async Task AssertLocksAfterFiveWrongChecksAsync(
        GarageApiFactory factory,
        HttpClient client,
        JobDetailDto job,
        int revision)
    {
        var work = await AddLineAsync(client, job.Id, revision, Line(JobLineKind.Labour, "Disc skim", "job", "1", 40_000));
        var v2 = await CreateEstimateAsync(client, job.Id, work.Revision);
        var verify = $"{await SendForApprovalAsync(factory, client, v2.Document.Id)}/verify";
        using var other = factory.CreateClient();
        for (var i = 1; i < 5; i++)
        {
            var wrong = await PostFormAsync(other, verify, null, Identity(job.JobNumber, "000000"));
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Assert.Equal((HttpStatusCode)423, (await PostFormAsync(other, verify, null, Identity(job.JobNumber, "000000"))).StatusCode);
        // Once locked, even the right details get the neutral page, the same as an unknown link.
        var right = await PostFormAsync(other, verify, null, Identity(job.JobNumber, CustomerPhone));
        Assert.Equal(HttpStatusCode.NotFound, right.StatusCode);
        var alerts = await GarageActors.ReadAsync<StaffAlertsDto>(await client.GetAsync("/api/alerts"));
        Assert.Contains(alerts.Alerts, a => a.Kind == StaffAlertKind.ApprovalRequestLocked);
        Assert.Contains(alerts.Alerts, a => a.Kind == StaffAlertKind.ApprovalAnswered);
    }

    private static async Task AssertDelayClearedAsync(HttpClient client, JobDetailDto job)
    {
        var afterAnswer = await client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{job.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal(JobDelayReason.None, afterAnswer!.DelayReason);
    }

    internal static async Task MarkWaitingForApprovalAsync(HttpClient client, JobDetailDto job)
    {
        var waiting = await JobBookIntegrationTests.PostStatusAsync(
            client, job.Id, job.Revision, JobWorkStatus.InProgress, JobDelayReason.WaitingForApproval);
        Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
    }

    internal static async Task<(WorkshopActor Owner, JobDetailDto Job)> SetupJobAsync(
        GarageApiFactory factory,
        string ownerEmail,
        string plate,
        string customerEmail)
    {
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", ownerEmail, "Apex Motors");
        var customerResponse = await owner.Client.PostAsJsonAsync(
            "/api/customers",
            new CustomerRequest("Ravi Kumar", CustomerPhone, customerEmail),
            GarageApiFactory.JsonOptions);
        var customer = await GarageActors.ReadAsync<CustomerDto>(customerResponse);
        var vehicle = await GarageActors.CreateVehicleAsync(owner.Client, customer.Id, plate);
        var opened = await owner.Client.PostAsJsonAsync(
            "/api/jobs",
            GarageActors.OpenRequest(customer, vehicle),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        return (owner, await GarageActors.ReadAsync<JobDetailDto>(opened));
    }

    internal static JobLineRequest Line(JobLineKind kind, string description, string unit, string quantity, long price) =>
        new(0, kind, description, $"Needed for {description}", $"Without {description} the car is unsafe", unit, quantity, price);

    internal static async Task<JobWorkDto> GetWorkAsync(HttpClient client, Guid jobId) =>
        await GarageActors.ReadAsync<JobWorkDto>(await client.GetAsync($"/api/jobs/{jobId}/work"));

    internal static async Task<JobWorkDto> AddLineAsync(HttpClient client, Guid jobId, int revision, JobLineRequest line)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/lines",
            line with { ExpectedRevision = revision },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await GarageActors.ReadAsync<JobWorkDto>(response);
    }

    internal static async Task<WorkDocumentResult> CreateEstimateAsync(HttpClient client, Guid jobId, int revision)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/estimates",
            new CreateEstimateRequest(revision, Guid.NewGuid(), "en-IN"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await GarageActors.ReadAsync<WorkDocumentResult>(response);
    }

    internal static async Task<string> SendForApprovalAsync(GarageApiFactory factory, HttpClient client, Guid documentId)
    {
        var response = await client.PostAsync($"/api/estimates/{documentId}/approval-requests", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var mail = await factory.EmailSender.WaitForApprovalRequestAsync();
        return new Uri(mail.ApprovalUrl).AbsolutePath;
    }

    private static async Task<JobWorkDto> ApproveOnlineAsync(
        GarageApiFactory factory,
        HttpClient staff,
        JobDetailDto job,
        string path)
    {
        using var cust = factory.CreateClient();
        var wrong = await PostFormAsync(cust, $"{path}/verify", null, Identity(job.JobNumber, "111111"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        var cookie = await VerifyAsync(cust, path, "#" + job.JobNumber.ToLowerInvariant(), CustomerPhone);
        var work = await GetWorkAsync(staff, job.Id);
        var fields = new List<KeyValuePair<string, string>> { new("comment", "Yes, please do it") };
        foreach (var line in work.Lines.Where(l => l.Status == LineApprovalStatus.NeedsApproval))
        {
            var id = line.Id.ToString("N");
            fields.Add(new("item", id));
            fields.Add(new("decision_" + id, "approve"));
        }

        var review = await PostFormAsync(cust, $"{path}/review", cookie, fields);
        Assert.Equal(HttpStatusCode.OK, review.StatusCode);
        var decided = await PostFormAsync(cust, $"{path}/decision", cookie, fields);
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        return await GetWorkAsync(staff, job.Id);
    }

    private static async Task<JobWorkDto> RecordUsedAsync(HttpClient client, Guid jobId, Guid lineId, string quantity)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/lines/{lineId}/entries",
            new WorkEntryRequest(Guid.NewGuid(), quantity),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await GarageActors.ReadAsync<JobWorkDto>(response);
    }

    private static async Task<string> VerifyAsync(HttpClient client, string path, string jobNumber, string phone)
    {
        var response = await PostFormAsync(client, $"{path}/verify", null, Identity(jobNumber, phone));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookieHeader = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/a/", cookieHeader, StringComparison.OrdinalIgnoreCase);
        return cookieHeader.Split(';')[0];
    }

    private static List<KeyValuePair<string, string>> Identity(string jobNumber, string phone) =>
        [new("jobNumber", jobNumber), new("phoneDigits", phone)];

    private static List<KeyValuePair<string, string>> Decision(Guid lineId, string decision, string comment)
    {
        var id = lineId.ToString("N", CultureInfo.InvariantCulture);
        return [new("item", id), new("decision_" + id, decision), new("comment", comment)];
    }

    private static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string url,
        string? cookie,
        IEnumerable<KeyValuePair<string, string>> fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await client.SendAsync(request);
    }
}
