using System.Net;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Fourth review round: requests sent in the same clock tick never list a replaced request as the newest, and
/// "mark all read" leaves alerts on jobs the member cannot see now untouched.
/// </summary>
[Collection("Garage Integration")]
public sealed class ApprovalReviewRound4IntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private const int SendsInOneTick = 6;

    private string Blob => azurite.ConnectionString;

    [Fact]
    public async Task RequestsSentInTheSameClockTick_TheLiveOneIsTheNewest_AndCanBeResent()
    {
        // The clock never moves, so every request has the same SentAt. Ordering by ID alone would put a replaced
        // request first in about five runs out of six.
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "same-tick@g.in", "KL07ST0001", "st@gmail.com");
        var (_, _, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        for (var i = 1; i < SendsInOneTick; i++)
        {
            await ApprovalPage.SendAsync(factory, owner.Client, documentId);
        }

        var requests = (await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests;
        Assert.Equal(SendsInOneTick, requests.Count);
        Assert.Single(requests.Select(r => r.SentAt).Distinct());
        var newest = requests[0];
        Assert.Equal(ApprovalRequestStatus.Sent, newest.Status);
        Assert.True(newest.CanResend);
        Assert.All(requests.Skip(1), r => Assert.Equal(ApprovalRequestStatus.Replaced, r.Status));

        var resent = await owner.Client.PostAsync($"/api/approval-requests/{newest.Id}/resend", null);
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
    }

    [Fact]
    public async Task MarkAllRead_LeavesAlertsOnAJobTheMemberWasMovedOff_UnreadWhenItComesBack()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, moving) = await Stage5.SetupJobAsync(factory, "mark-all@g.in", "KL07MA0001", "ma@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "mark-all-m@g.in", WorkshopRole.Mechanic);
        var (_, _, staying) = await ApprovalPage.OpenJobAsync(owner.Client, "KL07MA0002", "mb@gmail.com");
        foreach (var job in new[] { moving, staying })
        {
            await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
            var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
            using var cust = factory.CreateClient();
            var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);
            var answers = ApprovalPage.Answers([(work.Lines.Single().Id, "approve")], "Please go ahead");
            Assert.Equal(HttpStatusCode.OK, (await ApprovalPage.DecideAsync(cust, path, cookie, answers)).StatusCode);
        }

        var before = await ApprovalPage.AlertsAsync(mechanic.Client);
        Assert.Contains(before.Alerts, a => a.JobId == moving.Id && a.ReadAt == null);
        Assert.Contains(before.Alerts, a => a.JobId == staying.Id && a.ReadAt == null);

        await WorkCalls.AssignAsync(owner.Client, moving.Id, owner.MemberId);
        var marked = await mechanic.Client.PostAsync("/api/alerts/read", null);
        Assert.Equal(HttpStatusCode.NoContent, marked.StatusCode);
        var afterMark = await ApprovalPage.AlertsAsync(mechanic.Client);
        Assert.Equal(0, afterMark.UnreadCount);
        Assert.All(afterMark.Alerts, a => Assert.NotNull(a.ReadAt));

        // The job comes back: its alert was hidden when "mark all read" ran, so it is still unread.
        await WorkCalls.AssignAsync(owner.Client, moving.Id, mechanic.MemberId);
        var back = await ApprovalPage.AlertsAsync(mechanic.Client);
        Assert.Contains(back.Alerts, a => a.JobId == moving.Id && a.ReadAt == null);
        Assert.All(back.Alerts.Where(a => a.JobId == staying.Id), a => Assert.NotNull(a.ReadAt));
        Assert.Equal(back.Alerts.Count(a => a.ReadAt == null), back.UnreadCount);
    }
}
