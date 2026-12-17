using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Persistence.Repositories;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class WorkCompleteAccessIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task WaitingApprovalIsUnavailableWhileWorkIsCompleteAndResumesAfterReopening()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "pause@g.in", "KL07PA0032", "pause@gmail.com");
        var client = owner.Client;
        var (path, _, _) = await ApprovalPage.EstimateAndSendAsync(factory, client, job.Id, ("Brake pads", 180_000));
        using var verified = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(verified, path, job.JobNumber);
        var work = await Stage5.GetWorkAsync(client, job.Id);
        var start = await JobBookIntegrationTests.PostStatusAsync(client, job.Id, work.Revision, JobWorkStatus.InProgress);
        var active = await GarageActors.ReadAsync<JobDetailDto>(start);
        var finish = await JobBookIntegrationTests.PostStatusAsync(client, job.Id, active.Revision, JobWorkStatus.WorkComplete);
        var completed = await GarageActors.ReadAsync<JobDetailDto>(finish);

        using var visitor = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(path)).StatusCode);
        var verify = await ApprovalPage.TryVerifyAsync(visitor, path, job.JobNumber);
        Assert.Equal(HttpStatusCode.NotFound, verify.StatusCode);
        Assert.False(verify.Headers.Contains("Set-Cookie"));
        // The verified customer sees the neutral page, but the browser keeps its session (no Set-Cookie at all), so
        // the cookie sent after reopening below is the one a real browser would still hold.
        var paused = await ApprovalPage.GetAsync(verified, path, cookie);
        Assert.Equal(HttpStatusCode.NotFound, paused.StatusCode);
        Assert.False(paused.Headers.Contains("Set-Cookie"));
        Assert.DoesNotContain("Brake pads", await ApprovalPage.BodyAsync(paused), StringComparison.Ordinal);
        var pausedDecision = await ApprovalPage.DecideAsync(
            verified,
            path,
            cookie,
            ApprovalPage.Answers([(Guid.NewGuid(), "approve")], "Please go ahead"));
        Assert.Equal(HttpStatusCode.NotFound, pausedDecision.StatusCode);
        Assert.False(pausedDecision.Headers.Contains("Set-Cookie"));

        // A browser without a live session for this link gets the neutral page like any ended link.
        var stranger = await ApprovalPage.GetAsync(visitor, path, PublicApprovalsController.SessionCookieName + "=not-a-session");
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.True(stranger.Headers.Contains("Set-Cookie"));

        var reopen = await JobBookIntegrationTests.PostStatusAsync(client, job.Id, completed.Revision, JobWorkStatus.InProgress);
        Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        var resumed = await ApprovalPage.GetAsync(verified, path, cookie);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Contains("Brake pads", await ApprovalPage.BodyAsync(resumed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpiredButUnsweptWaitingLinkOnCompletedJob_IsUnavailableNotPaused_OnEveryEndpoint()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "pause-exp@g.in", "KL07PE0033", "pause-exp@gmail.com");
        var client = owner.Client;
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, client, job.Id, ("Brake pads", 180_000));
        using var verified = factory.CreateClient();
        var cookie = await ApprovalPage.VerifyAsync(verified, path, job.JobNumber);
        var current = await Stage5.GetWorkAsync(client, job.Id);
        var start = await JobBookIntegrationTests.PostStatusAsync(client, job.Id, current.Revision, JobWorkStatus.InProgress);
        var active = await GarageActors.ReadAsync<JobDetailDto>(start);
        var finish = await JobBookIntegrationTests.PostStatusAsync(client, job.Id, active.Revision, JobWorkStatus.WorkComplete);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);

        // Past its expiry but not yet swept: the request is still Waiting, and the session is still live.
        var requestId = work.Requests.Single().Id;
        await ApprovalSql.ExecAsync(db, $"UPDATE approval_requests SET expires_at = now() - interval '1 minute' WHERE id = '{requestId}'");

        // Expiry wins over the pause everywhere: the neutral page, and the session cookie is cleared.
        var answers = ApprovalPage.Answers([(work.Lines.Single().Id, "approve")], "Please go ahead");
        var page = await ApprovalPage.GetAsync(verified, path, cookie);
        var review = await ApprovalPage.PostFormAsync(verified, $"{path}/review", cookie, answers);
        var decision = await ApprovalPage.DecideAsync(verified, path, cookie, answers);
        Assert.All([page, review, decision], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.All([page, review, decision], ApprovalLinkReviewRound3IntegrationTests.AssertSessionCookieCleared);
    }

    [Fact]
    public async Task PhotoWriteUsesBriefLockBudgetWhenAJobChangeHoldsTheRow()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "photo-lock@g.in", "Lock budget");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Anu", "MH12PH0153");
        var scope = new WorkshopScope(owner.Session.ActiveWorkshop!.WorkshopId, owner.MemberId, WorkshopRole.Owner);
        await AssertLockBudgetAsync(db.RuntimeConnectionString, scope, job.Id);
    }

    private static async Task AssertLockBudgetAsync(string connectionString, WorkshopScope scope, Guid jobId)
    {
        var options = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(RowLockCommandInterceptor.Instance)
            .Options;
        await using var writer = new GarageDbContext(options);
        await using var other = new GarageDbContext(options);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await using var tx = await writer.BeginWorkshopTransactionAsync(scope.WorkshopId, limit.Token);
        var locked = await writer.Jobs.Where(j => j.Id == jobId).ForNoKeyUpdate().LockSingleOrDefaultAsync(writer, limit.Token);
        Assert.NotNull(locked);
        var waits = new DatabaseLockTimeouts(Options.Create(new DatabaseLockOptions { Brief = TimeSpan.FromMilliseconds(100) }));
        var photos = new PhotoPersistence(other, waits);
        var error = await Assert.ThrowsAsync<PostgresException>(
            () => photos.RemoveAsync(scope, jobId, Guid.NewGuid(), DateTimeOffset.UtcNow, limit.Token));
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
    }
}
