using System.Globalization;
using System.Net;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Third review round on approval links and alerts: an ended link answers by its own state (404 cancelled, 410
/// replaced) even after staff recorded an answer, a browser without a session cookie is never sent one to clear, and
/// a mechanic moved off a job stops seeing its alerts.
/// </summary>
[Collection("Garage Integration")]
public sealed class ApprovalLinkReviewRound3IntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private string Blob => azurite.ConnectionString;

    [Fact]
    public async Task CancelledLink_AnsweredByStaffAfterwards_IsTheNeutralPage_NotAlreadyAnswered()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "cancel-ans@g.in", "KL07CA0001", "ca@gmail.com");
        var (path, work, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var lineId = work.Lines.Single().Id;

        var cancelled = await owner.Client.DeleteAsync($"/api/approval-requests/{work.Requests.Single().Id}");
        Assert.True(cancelled.IsSuccessStatusCode);
        var recorded = await WorkCalls.RecordApprovalAsync(owner.Client, documentId, (lineId, true));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);

        var answers = ApprovalPage.Answers([(lineId, "approve")], "Please go ahead");
        var decided = await ApprovalPage.DecideAsync(cust, path, cookie, answers);
        Assert.Equal(HttpStatusCode.NotFound, decided.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ApprovalPage.GetAsync(cust, path, cookie)).StatusCode);

        // Without a session cookie there is nothing to clear: no Set-Cookie on the review or the decision post.
        using var fresh = factory.CreateClient();
        var review = await ApprovalPage.PostFormAsync(fresh, $"{path}/review", null, answers);
        var decision = await ApprovalPage.DecideAsync(fresh, path, null, answers);
        Assert.All([review, decision], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.All([review, decision], r => Assert.False(r.Headers.Contains("Set-Cookie")));

        // A browser that had the session is told to drop it.
        var withCookie = await ApprovalPage.PostFormAsync(cust, $"{path}/review", cookie, answers);
        Assert.Equal(HttpStatusCode.NotFound, withCookie.StatusCode);
        AssertSessionCookieCleared(withCookie);
    }

    /// <summary>The response's only Set-Cookie ends `sg_approval_session`: empty value, already expired, on its path.</summary>
    internal static void AssertSessionCookieCleared(HttpResponseMessage response)
    {
        var header = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        var parts = header.Split(';', StringSplitOptions.TrimEntries);
        Assert.Equal(PublicApprovalsController.SessionCookieName + "=", parts[0]);
        var attributes = parts.Skip(1)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : string.Empty, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("/a/", attributes["path"]);
        var expired = attributes.TryGetValue("max-age", out var maxAge)
            ? int.Parse(maxAge, CultureInfo.InvariantCulture) <= 0
            : DateTimeOffset.Parse(attributes["expires"], CultureInfo.InvariantCulture) < DateTimeOffset.UtcNow;
        Assert.True(expired, $"Set-Cookie does not expire the session: {header}");
    }

    [Fact]
    public async Task ReplacedLink_AnsweredOnItsReplacement_IsReplaced_NotAlreadyAnswered()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "replace-ans@g.in", "KL07RA0002", "rans@gmail.com");
        var (oldPath, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var oldCookie = await ApprovalPage.VerifyAsync(cust, oldPath, job.JobNumber);
        var lineId = work.Lines.Single().Id;

        // A newer version replaces the first request. Staff then record the answer, which settles the new request.
        var documentId = await ApprovalPage.SendNewVersionAsync(factory, owner.Client, job.Id);
        var recorded = await WorkCalls.RecordApprovalAsync(owner.Client, documentId, (lineId, true));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        var requests = (await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests;
        Assert.Contains(requests, r => r.Status == ApprovalRequestStatus.Replaced);

        var answers = ApprovalPage.Answers([(lineId, "approve")], "Please go ahead");
        var decided = await ApprovalPage.DecideAsync(cust, oldPath, oldCookie, answers);
        Assert.Equal(HttpStatusCode.Gone, decided.StatusCode);
        Assert.Contains("This estimate has been replaced", await ApprovalPage.BodyAsync(decided), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MechanicMovedOffAJob_NoLongerSeesItsAlerts_OrCountsThemAsUnread()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "alert-scope@g.in", "KL07AS0001", "as@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "alert-scope-m@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
        var answers = ApprovalPage.Answers([(work.Lines.Single().Id, "approve")], "Please go ahead");
        Assert.Equal(HttpStatusCode.OK, (await ApprovalPage.DecideAsync(cust, path, cookie, answers)).StatusCode);

        var assigned = await ApprovalPage.AlertsAsync(mechanic.Client);
        Assert.Contains(assigned.Alerts, a => a.JobId == job.Id && a.Kind == StaffAlertKind.ApprovalAnswered);
        Assert.True(assigned.UnreadCount > 0);

        await WorkCalls.AssignAsync(owner.Client, job.Id, owner.MemberId);
        var moved = await ApprovalPage.AlertsAsync(mechanic.Client);
        Assert.DoesNotContain(moved.Alerts, a => a.JobId == job.Id);
        Assert.Equal(0, moved.UnreadCount);
        Assert.Contains((await ApprovalPage.AlertsAsync(owner.Client)).Alerts, a => a.JobId == job.Id);
    }
}
