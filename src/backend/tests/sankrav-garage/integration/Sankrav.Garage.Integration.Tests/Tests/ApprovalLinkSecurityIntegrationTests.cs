using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Application.Features.Work.Handlers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// The approval link before and around the identity check: one neutral page for every ended link, no answer without a
/// session, sessions ending on resend, lock alerts, cross-site posts and the contact-change flag.
/// </summary>
[Collection("Garage Integration")]
public sealed class ApprovalLinkSecurityIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private string Blob => azurite.ConnectionString;

    [Fact]
    public async Task EndedLinks_UnknownLockedCancelledExpired_AllShowTheSameNeutralPage()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "neutral@g.in", "KL07NT0001", "n1@gmail.com");
        using var cust = factory.CreateClient();

        var unknown = await NeutralBodyAsync(cust, "/a/" + new string('x', 43), job.JobNumber);

        // Locked: five wrong tries. The fifth says so; every later visit is neutral.
        var (lockedPath, _, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        for (var i = 1; i < 5; i++)
        {
            var wrong = await ApprovalPage.TryVerifyAsync(cust, lockedPath, job.JobNumber, "000000");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var locking = await ApprovalPage.PostFormAsync(cust, $"{lockedPath}/verify", null, ApprovalPage.Identity(job.JobNumber, "000000"));
        Assert.Equal((HttpStatusCode)423, locking.StatusCode);
        var locked = await NeutralBodyAsync(cust, lockedPath, job.JobNumber);

        // Cancelled by staff.
        var (cancelledPath, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Disc skim", 40_000));
        var open = Assert.Single(work.Requests, r => r.Status == ApprovalRequestStatus.Sent);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.DeleteAsync($"/api/approval-requests/{open.Id}")).StatusCode);
        var cancelled = await NeutralBodyAsync(cust, cancelledPath, job.JobNumber);

        // Expired: a Hindi estimate, so the neutral page also proves it ignores the request's language.
        var (expiredPath, _, _) = await EstimateInHindiAndSendAsync(factory, owner.Client, job.Id);
        clock.Advance(TimeSpan.FromDays(15));
        var expired = await NeutralBodyAsync(cust, expiredPath, job.JobNumber);

        Assert.Equal(unknown, locked);
        Assert.Equal(unknown, cancelled);
        Assert.Equal(unknown, expired);
        Assert.DoesNotContain("Apex Motors", unknown, StringComparison.Ordinal);
        Assert.Contains("lang=\"en-IN\"", unknown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Decision_WithoutSession_IsRefusedBeforeAnyStateIsRead_AndCrossSitePostsAreRefused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "nosession@g.in", "KL07NS0001", "n2@gmail.com");
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var answers = ApprovalPage.Answers(work.Lines.Select(l => (l.Id, "approve")), "Please go ahead");
        using var cust = factory.CreateClient();

        var noSession = await ApprovalPage.PostFormAsync(cust, $"{path}/decision", null, answers);
        Assert.Equal(HttpStatusCode.Unauthorized, noSession.StatusCode);
        var body = await noSession.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Brake pads", body, StringComparison.Ordinal);
        Assert.Contains("name=\"phoneDigits\"", body, StringComparison.Ordinal);

        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var crossSite = new Dictionary<string, string> { ["Sec-Fetch-Site"] = "cross-site" };
        var foreignOrigin = new Dictionary<string, string> { ["Origin"] = "https://evil.example" };
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await ApprovalPage.PostFormAsync(cust, $"{path}/decision", cookie, answers, crossSite)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await ApprovalPage.PostFormAsync(cust, $"{path}/verify", null, ApprovalPage.Identity(job.JobNumber, "012345"), foreignOrigin))
                .StatusCode);
        Assert.Empty((await Stage5.GetWorkAsync(owner.Client, job.Id)).Approvals);

        var sameOrigin = new Dictionary<string, string> { ["Sec-Fetch-Site"] = "same-origin" };
        var allowed = await ApprovalPage.PostFormAsync(cust, $"{path}/decision", cookie, answers, sameOrigin);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Resend_EndsEarlierSessions_GoesToTheCurrentEmail_AndFlagsTheSendersEmailChange()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "resend@g.in", "KL07RS0001", "old@gmail.com");
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var oldCookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var request = Assert.Single(work.Requests);
        Assert.False(request.SenderChangedContact);

        // The owner changes the customer's email, then resends.
        await ApprovalPage.ChangeEmailAsync(owner.Client, job.CustomerId, "new@gmail.com");
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PostAsync($"/api/approval-requests/{request.Id}/resend", null)).StatusCode);
        var mail = await factory.EmailSender.WaitForApprovalRequestAsync();
        Assert.Equal("new@gmail.com", mail.RecipientEmail);
        var newPath = new Uri(mail.ApprovalUrl).AbsolutePath;

        // A browser that passed the check before the resend must pass it again.
        var answers = ApprovalPage.Answers(work.Lines.Select(l => (l.Id, "approve")), "Please go ahead");
        Assert.Equal(HttpStatusCode.Unauthorized, (await ApprovalPage.DecideAsync(cust, newPath, oldCookie, answers)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ApprovalPage.GetAsync(cust, path, oldCookie)).StatusCode);

        var resent = (await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests.Single();
        Assert.Equal("n•••@g•••.com", resent.RecipientEmailMasked);
        Assert.True(resent.SenderChangedContact);

        var cookie = await ApprovalPage.VerifyAsync(cust, newPath, job.JobNumber);
        Assert.Equal(HttpStatusCode.OK, (await ApprovalPage.PostFormAsync(cust, $"{newPath}/decision", cookie, answers)).StatusCode);
        var answered = await Stage5.GetWorkAsync(owner.Client, job.Id);
        Assert.Equal(ApprovalConcern.SenderChangedContact, Assert.Single(answered.Approvals).Concern);
        Assert.Contains((await ApprovalPage.AlertsAsync(owner.Client)).Alerts, a => a.Kind == StaffAlertKind.AnswerFlagged);
    }

    [Fact]
    public async Task SenderChangedContact_IgnoresNameFixes_AndCountsAnEmailSavedFromAShareLink()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "flag@g.in", "KL07FL0001", "f1@gmail.com");

        // A name typo fix by the sender is recorded but does not flag the request, also when the number was saved
        // before +91 was added to it.
        await ApprovalSql.ExecAsync(db, "UPDATE customers SET phone = '98470 12345', phone_normalized = '9847012345'");
        var rename = await owner.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new { name = "Ravi Kumaar", phone = "98470 12345" },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var (_, work, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        Assert.False(Assert.Single(work.Requests).SenderChangedContact);

        // Stage 4: sharing the estimate to a new address and saving it on the customer is a recorded email change.
        var link = await owner.Client.PostAsJsonAsync(
            $"/api/documents/{documentId}/links",
            new CreateDocumentLinkRequest("shared@gmail.com", 7),
            GarageApiFactory.JsonOptions);
        Assert.True(link.IsSuccessStatusCode, $"link creation returned {(int)link.StatusCode}");
        var history = await GarageActors.ReadAsync<IReadOnlyList<JobEventDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/history"));
        Assert.DoesNotContain(history, e => e.Changes.Any(c => c.Field == "phone"));
        var change = Assert.Single(history, e => e.Kind == JobEventKind.CustomerChanged && e.Changes.Any(c => c.Field == "email"));
        Assert.Contains(change.Changes, c => c.Field == "email" && c.To == "s•••@g•••.com");

        var (_, resentWork, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Disc skim", 40_000));
        Assert.True(resentWork.Requests.Single(r => r.Status == ApprovalRequestStatus.Sent).SenderChangedContact);
    }

    [Fact]
    public async Task LockAlertsTheSenderAndEveryAdviserManagerAndOwner()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "lock@g.in", "KL07LK0001", "l1@gmail.com");
        var actors = new GarageActors(factory);
        var adviser = await actors.AddStaffAsync(owner, "Adi", "lock-adviser@g.in", WorkshopRole.Adviser);
        var manager = await actors.AddStaffAsync(owner, "Mani", "lock-manager@g.in", WorkshopRole.Manager);
        var mechanic = await actors.AddStaffAsync(owner, "Mech", "lock-mech@g.in", WorkshopRole.Mechanic);
        var (path, _, _) = await ApprovalPage.EstimateAndSendAsync(factory, adviser.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        for (var i = 0; i < 5; i++)
        {
            await ApprovalPage.PostFormAsync(cust, $"{path}/verify", null, ApprovalPage.Identity(job.JobNumber, "000000"));
        }

        foreach (var staff in new[] { owner, adviser, manager })
        {
            Assert.Single((await ApprovalPage.AlertsAsync(staff.Client)).Alerts, a => a.Kind == StaffAlertKind.ApprovalRequestLocked);
        }

        var mechanicAlerts = await ApprovalPage.AlertsAsync(mechanic.Client);
        Assert.DoesNotContain(mechanicAlerts.Alerts, a => a.Kind == StaffAlertKind.ApprovalRequestLocked);
    }

    [Fact]
    public async Task ExpiryWorker_EndsTheRequestAndAlertsTheSender_AndStaleQueuedEmailBecomesFailed()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "expiry@g.in", "KL07EX0001", "e1@gmail.com");
        var (_, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var request = Assert.Single(work.Requests);
        var expiry = factory.Services.GetRequiredService<Sankrav.Garage.Infrastructure.Documents.ApprovalExpiry>();
        var ct = TestContext.Current.CancellationToken;

        // An email that never left "queued" (the process stopped mid-send) is failed after 20 minutes.
        // The send must finish first (and must have succeeded), or the test would race the mail worker.
        await ApprovalReviewRound2IntegrationTests.WaitForEmailStatusAsync(owner.Client, job.Id, DocumentCodeEmailStatus.Sent);

        await ExecAsync(db, $"UPDATE approval_requests SET email_status = 'Queued' WHERE id = '{request.Id}'");
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, await expiry.RunOnceAsync(ct));
        Assert.Equal(DocumentCodeEmailStatus.Queued, await EmailStatusAsync(owner.Client, job.Id));
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(0, await expiry.RunOnceAsync(ct));
        Assert.Equal(DocumentCodeEmailStatus.Failed, await EmailStatusAsync(owner.Client, job.Id));
        Assert.Contains((await ApprovalPage.AlertsAsync(owner.Client)).Alerts, a => a.Kind == StaffAlertKind.ApprovalEmailFailed);

        clock.Advance(TimeSpan.FromDays(4));
        Assert.Equal(1, await expiry.RunOnceAsync(ct));
        Assert.Equal(0, await expiry.RunOnceAsync(ct));
        var expired = (await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests.Single();
        Assert.Equal(ApprovalRequestStatus.Expired, expired.Status);
        Assert.Contains((await ApprovalPage.AlertsAsync(owner.Client)).Alerts, a => a.Kind == StaffAlertKind.ApprovalRequestExpired);
    }

    private static async Task<string> NeutralBodyAsync(HttpClient cust, string path, string jobNumber)
    {
        var page = await cust.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        var body = await page.Content.ReadAsStringAsync();
        var verify = await ApprovalPage.TryVerifyAsync(cust, path, jobNumber);
        Assert.Equal(HttpStatusCode.NotFound, verify.StatusCode);
        Assert.Equal(body, await verify.Content.ReadAsStringAsync());
        var decide = await ApprovalPage.PostFormAsync(cust, $"{path}/decision", null, [new("comment", "Please go ahead")]);
        Assert.Equal(HttpStatusCode.NotFound, decide.StatusCode);
        Assert.Equal(body, await decide.Content.ReadAsStringAsync());
        return body;
    }

    private static async Task<(string Path, JobWorkDto Work, Guid DocumentId)> EstimateInHindiAndSendAsync(
        GarageApiFactory factory,
        HttpClient staff,
        Guid jobId)
    {
        var work = await Stage5.GetWorkAsync(staff, jobId);
        work = await Stage5.AddLineAsync(
            staff,
            jobId,
            work.Revision,
            Stage5.Line(JobLineKind.Labour, "Wheel alignment", "job", "1", 60_000));
        var created = await staff.PostAsJsonAsync(
            $"/api/jobs/{jobId}/estimates",
            new CreateEstimateRequest(work.Revision, Guid.NewGuid(), "hi-IN"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var estimate = await GarageActors.ReadAsync<WorkDocumentResult>(created);
        var path = await ApprovalPage.SendAsync(factory, staff, estimate.Document.Id);
        return (path, await Stage5.GetWorkAsync(staff, jobId), estimate.Document.Id);
    }

    private static async Task<DocumentCodeEmailStatus> EmailStatusAsync(HttpClient staff, Guid jobId) =>
        (await Stage5.GetWorkAsync(staff, jobId)).Requests.Single().EmailStatus;

    private static async Task ExecAsync(ClonedGarageDatabase db, string sql)
    {
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, migrator);
        await cmd.ExecuteNonQueryAsync();
    }
}
