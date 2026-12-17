using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Handlers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Second review round on online approval: superseded estimates are neither resent nor answerable (they read as
/// replaced), a verified customer on a replaced link is told so, resend is offered only when it would work, an
/// answered page keeps its session, sends for a hidden job read as "estimate not found", and a late email failure
/// never repeats its alert.
/// </summary>
[Collection("Garage Integration")]
public sealed class ApprovalReviewRound2IntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private string Blob => azurite.ConnectionString;

    [Fact]
    public async Task NewerVersionFrozenButNotSent_OldLinkReadsReplaced_AndItsRequestCannotBeResent()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "superseded@g.in", "KL07SU0001", "s1@gmail.com");
        var (v1Path, v1Work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, v1Path, job.JobNumber);
        var request = Assert.Single(v1Work.Requests);
        Assert.True(request.CanResend);

        // v2 is made (frozen) but not sent: v1's request is still open, yet only v2 can be answered now.
        var skim = Stage5.Line(JobLineKind.Labour, "Disc skim", "job", "1", 40_000);
        var work = await Stage5.AddLineAsync(owner.Client, job.Id, v1Work.Revision, skim);
        await Stage5.CreateEstimateAsync(owner.Client, job.Id, work.Revision);
        work = await Stage5.GetWorkAsync(owner.Client, job.Id);
        Assert.False(Assert.Single(work.Requests).CanResend);
        var resend = await owner.Client.PostAsync($"/api/approval-requests/{request.Id}/resend", null);
        Assert.Equal(HttpStatusCode.Conflict, resend.StatusCode);
        Assert.Equal("Estimate.NotLatest", await WorkCalls.ErrorCodeAsync(resend));

        var page = await ApprovalPage.GetAsync(cust, v1Path, cookie);
        Assert.Equal(HttpStatusCode.Gone, page.StatusCode);
        var answers = ApprovalPage.Answers(v1Work.Lines.Select(l => (l.Id, "approve")), "Please go ahead");
        var decided = await ApprovalPage.DecideAsync(cust, v1Path, cookie, answers);
        Assert.Equal(HttpStatusCode.Gone, decided.StatusCode);
        var html = await ApprovalPage.BodyAsync(decided);
        Assert.Contains("This estimate has been replaced", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Choose approve or decline for every item.", html, StringComparison.Ordinal);
        Assert.Empty((await Stage5.GetWorkAsync(owner.Client, job.Id)).Approvals);
    }

    [Fact]
    public async Task VerifiedCustomerPostingOnAReplacedLink_IsToldItWasReplaced_NotAskedToVerifyAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "replaced2@g.in", "KL07RP0002", "r5@gmail.com");
        var (v1Path, v1Work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, v1Path, job.JobNumber);
        await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Disc skim", 40_000));

        var answers = ApprovalPage.Answers(v1Work.Lines.Select(l => (l.Id, "approve")), "Please go ahead");
        var decided = await ApprovalPage.DecideAsync(cust, v1Path, cookie, answers);
        Assert.Equal(HttpStatusCode.Gone, decided.StatusCode);
        var html = await ApprovalPage.BodyAsync(decided);
        Assert.Contains("This estimate has been replaced", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"phoneDigits\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnsweredPage_KeepsTheViewingSession_SoARefreshStillShowsTheAnswers()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "answered@g.in", "KL07AN0001", "a1@gmail.com");
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using var cust = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(cust, path, job.JobNumber);

        var answers = ApprovalPage.Answers([(work.Lines.Single().Id, "approve")], "Go ahead");
        var decided = await ApprovalPage.DecideAsync(cust, path, cookie, answers);
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        Assert.False(decided.Headers.Contains("Set-Cookie"));

        var refreshed = await ApprovalPage.GetAsync(cust, path, cookie);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.False(refreshed.Headers.Contains("Set-Cookie"));
        var html = await ApprovalPage.BodyAsync(refreshed);
        Assert.Contains("Your answer has been sent", html, StringComparison.Ordinal);
        Assert.Contains("Brake pads", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendingForAJobTheMechanicCannotSee_ReadsAsEstimateNotFound()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "hidden-job@g.in", "KL07HJ0001", "h1@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "hidden-mech@g.in", WorkshopRole.Mechanic);
        var work = await Stage5.GetWorkAsync(owner.Client, job.Id);
        var pads = Stage5.Line(JobLineKind.Part, "Brake pads", "set", "1", 180_000);
        work = await Stage5.AddLineAsync(owner.Client, job.Id, work.Revision, pads);
        var estimate = await Stage5.CreateEstimateAsync(owner.Client, job.Id, work.Revision);

        var send = await mechanic.Client.PostAsync($"/api/estimates/{estimate.Document.Id}/approval-requests", null);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal("Estimate.NotFound", await WorkCalls.ErrorCodeAsync(send));
        var unknown = await mechanic.Client.PostAsync($"/api/estimates/{Guid.NewGuid()}/approval-requests", null);
        Assert.Equal("Estimate.NotFound", await WorkCalls.ErrorCodeAsync(unknown));
    }

    [Fact]
    public async Task CanResend_FollowsTheResendRules_PricesContactAndAnsweredVersion()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "canresend@g.in", "KL07CR0001", "c2@gmail.com");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "canresend-mech@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        var (_, work, documentId) = await ApprovalPage.EstimateAndSendAsync(factory, mechanic.Client, job.Id, ("Brake pads", 180_000));
        var requestId = Assert.Single(work.Requests).Id;
        Assert.True(Assert.Single(work.Requests).CanResend);

        // Hidden prices: the mechanic may no longer send, so resend is not offered to them (owner still can).
        await WorkCalls.HidePricesFromMechanicsAsync(owner.Client);
        Assert.False(Assert.Single((await Stage5.GetWorkAsync(mechanic.Client, job.Id)).Requests).CanResend);
        var mechanicResend = await mechanic.Client.PostAsync($"/api/approval-requests/{requestId}/resend", null);
        Assert.Equal(HttpStatusCode.Forbidden, mechanicResend.StatusCode);
        Assert.True(Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests).CanResend);

        // No email on the customer: resend is refused, so it is not offered.
        var noEmail = await owner.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new { name = "Ravi Kumar", phone = Stage5.CustomerPhone, email = (string?)null },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, noEmail.StatusCode);
        Assert.False(Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests).CanResend);
        await ApprovalPage.ChangeEmailAsync(owner.Client, job.CustomerId, "c2@gmail.com");

        // The request expires, then staff record the answer by phone: the version is answered, so no resend.
        clock.Advance(TimeSpan.FromDays(4));
        await factory.Services.GetRequiredService<Sankrav.Garage.Infrastructure.Documents.ApprovalExpiry>()
            .RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.True(Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests).CanResend);
        var recorded = await WorkCalls.RecordApprovalAsync(owner.Client, documentId, (work.Lines.Single().Id, true));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        var answered = Assert.Single((await Stage5.GetWorkAsync(owner.Client, job.Id)).Requests);
        Assert.Equal(ApprovalRequestStatus.Expired, answered.Status);
        Assert.False(answered.CanResend);
        var resend = await owner.Client.PostAsync($"/api/approval-requests/{requestId}/resend", null);
        Assert.Equal("Approval.RequestNotOpen", await WorkCalls.ErrorCodeAsync(resend));
    }

    [Fact]
    public async Task LateEmailFailure_AfterTheStaleSweep_DoesNotRepeatTheAlert()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: Blob);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "late-fail@g.in", "KL07LF0001", "lf@gmail.com");
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var requestId = Assert.Single(work.Requests).Id;
        await WaitForEmailStatusAsync(owner.Client, job.Id, DocumentCodeEmailStatus.Sent);

        // Put the email back to "queued" as if the worker stalled; the sweep fails it and alerts once.
        await ApprovalSql.ExecAsync(db, $"UPDATE approval_requests SET email_status = 'Queued' WHERE id = '{requestId}'");
        clock.Advance(TimeSpan.FromMinutes(25));
        await SweepThenReportLateFailureAsync(factory, owner.Workshop.Id, requestId, path, clock.GetUtcNow());

        var alerts = await ApprovalPage.AlertsAsync(owner.Client);
        Assert.Single(alerts.Alerts, a => a.Kind == StaffAlertKind.ApprovalEmailFailed);
        var history = await GarageActors.ReadAsync<IReadOnlyList<Application.Features.Jobs.Contracts.JobEventDto>>(
            await owner.Client.GetAsync($"/api/jobs/{job.Id}/history"));
        Assert.Single(history, e => e.Kind == JobEventKind.ApprovalEmailFailed);
    }

    /// <summary>The stale-email sweep, then the mail worker's late "failed" report for the same link.</summary>
    private static async Task SweepThenReportLateFailureAsync(
        GarageApiFactory factory,
        Guid workshopId,
        Guid requestId,
        string path,
        DateTimeOffset now)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var persistence = scope.ServiceProvider.GetRequiredService<IApprovalPersistence>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpaqueTokenPrimitives>();
        var tokenHash = tokens.HashToken(GetPublicDocumentPageQueryHandler.NormalizeToken(path[(path.LastIndexOf('/') + 1)..]));
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(1, await persistence.FailStaleQueuedEmailsAsync(now, ct));
        await persistence.RecordEmailResultAsync(workshopId, requestId, tokenHash, false, now, ct);
    }

    internal static async Task WaitForEmailStatusAsync(HttpClient staff, Guid jobId, DocumentCodeEmailStatus expected)
    {
        var status = DocumentCodeEmailStatus.Queued;
        for (var i = 0; i < 100; i++)
        {
            status = Assert.Single((await Stage5.GetWorkAsync(staff, jobId)).Requests).EmailStatus;
            if (status == expected)
            {
                break;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Equal(expected, status);
    }
}
