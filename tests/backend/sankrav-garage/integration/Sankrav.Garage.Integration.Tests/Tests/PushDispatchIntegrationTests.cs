using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Stage 3 push dispatch: only committed alerts are pushed, at most once per (alert, binding), and only while the
/// member, the binding, its session family and the job's visibility all still allow it.
/// </summary>
[Collection("Garage Integration")]
public sealed class PushDispatchIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task CustomerAnswer_PushesEachRecipientsBindingOnce_WithOnlyTheIds()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "push-flow@g.in", "KL07PF0001", "pf@gmail.com");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "owner-phone-token");
        var (path, work, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        using (var customer = factory.CreateClient())
        {
            var cookie = await ApprovalPage.VerifyAsync(customer, path, job.JobNumber);
            var answers = ApprovalPage.Answers([(work.Lines.Single().Id, "approve")], "Please go ahead");
            Assert.Equal(HttpStatusCode.OK, (await ApprovalPage.DecideAsync(customer, path, cookie, answers)).StatusCode);
        }

        var alert = Assert.Single((await ApprovalPage.AlertsAsync(owner.Client)).Alerts);
        Assert.Equal(1, await PushCalls.DispatchAsync(factory));
        Assert.Equal(0, await PushCalls.DispatchAsync(factory));

        var push = Assert.Single(factory.PushSender.Attempts);
        Assert.Equal("owner-phone-token", push.Token);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["type"] = "staff_alert",
                ["bindingId"] = binding.ToString("D"),
                ["alertId"] = alert.Id.ToString("D"),
            },
            push.Data);
        Assert.Equal("Sent", await PushCalls.DeliveryStatusAsync(db, alert.Id, binding));
    }

    [Fact]
    public async Task AnAlertPlannedAgain_IsNeverSentTwiceToTheSameBinding()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-dedupe@g.in");
        await PushCalls.RegisterPhoneAsync(owner, "dedupe-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        Assert.Equal(1, await PushCalls.DispatchAsync(factory));

        // As if a crash had lost the "planned" mark: the ledger key (alert, binding) still allows one push only.
        await ApprovalSql.ExecAsync(db, $"UPDATE staff_alerts SET push_pending = true WHERE id = '{alert}'");
        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Single(PushCalls.AttemptsFor(factory, alert));
        Assert.Equal(1L, await ApprovalSql.CountAsync(db, $"SELECT count(*) FROM push_deliveries WHERE alert_id = '{alert}'"));
    }

    [Fact]
    public async Task AnUncommittedOrRolledBackAlert_IsNeverPushed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-rollback@g.in");
        await PushCalls.RegisterPhoneAsync(owner, "rollback-token");
        var alert = Guid.NewGuid();

        await using (var conn = new NpgsqlConnection(db.MigratorConnectionString))
        {
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            var sql = PushCalls.AlertInsertSql(alert, owner.Workshop.Id, job.Id, owner.MemberId);
            await using var insert = new NpgsqlCommand(sql, conn, tx);
            await insert.ExecuteNonQueryAsync();

            Assert.Equal(0, await PushCalls.DispatchAsync(factory)); // not committed yet: invisible to the dispatcher
            await tx.RollbackAsync();
        }

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Empty(factory.PushSender.Attempts);
        Assert.Equal(0L, await ApprovalSql.CountAsync(db, "SELECT count(*) FROM push_deliveries"));
    }

    [Fact]
    public async Task AMechanicMovedOffTheJobAfterTheAlert_GetsNoPush()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-moved@g.in");
        var mechanic = await new GarageActors(factory).AddStaffAsync(owner, "Manu", "push-moved-m@g.in", WorkshopRole.Mechanic);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        var (_, binding) = await PushCalls.RegisterPhoneAsync(mechanic, "mechanic-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, mechanic.MemberId);
        await WorkCalls.AssignAsync(owner.Client, job.Id, owner.MemberId);

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Empty(factory.PushSender.Attempts);
        Assert.Equal("Suppressed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
    }

    [Fact]
    public async Task AMemberNoLongerActive_GetsNoPush_EvenIfTheBindingWasMissedByCleanup()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-removed@g.in");
        var adviser = await new GarageActors(factory).AddStaffAsync(owner, "Nila", "push-removed-a@g.in", WorkshopRole.Adviser);
        var (_, binding) = await PushCalls.RegisterPhoneAsync(adviser, "adviser-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, adviser.MemberId);

        // Behind the API's back: the member is removed but the binding and session stay.
        await ApprovalSql.ExecAsync(db, $"UPDATE workshop_members SET status = 'Removed' WHERE id = '{adviser.MemberId}'");

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Suppressed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
    }

    [Fact]
    public async Task RemovalRoleChangeAndSignOut_DeleteTheBindings_SoQueuedAlertsAreNotPushed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-ends@g.in");
        var removed = await actors.AddStaffAsync(owner, "Ravi", "push-ends-r@g.in", WorkshopRole.Adviser);
        var promoted = await actors.AddStaffAsync(owner, "Sita", "push-ends-p@g.in", WorkshopRole.Adviser);
        var leaving = await actors.AddStaffAsync(owner, "Tara", "push-ends-l@g.in", WorkshopRole.Adviser);
        foreach (var actor in new[] { removed, promoted, leaving })
        {
            await PushCalls.RegisterPhoneAsync(actor, $"token-{actor.MemberId}");
            await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, actor.MemberId);
        }

        var w = owner.Workshop.Id;
        var removal = await owner.Client.DeleteAsync($"/api/workshops/{w}/members/{removed.MemberId}");
        Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        var roleChange = await owner.Client.PatchAsJsonAsync(
            $"/api/workshops/{w}/members/{promoted.MemberId}",
            new ChangeMemberRoleRequest(WorkshopRole.Manager));
        Assert.Equal(HttpStatusCode.OK, roleChange.StatusCode);
        var signOut = await leaving.Client.PostAsJsonAsync(
            "/api/auth/sign-out",
            new SignOutRequest(leaving.Session.RefreshToken),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);

        Assert.Equal(0L, await PushCalls.BindingCountAsync(db, "true"));
        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Empty(factory.PushSender.Attempts);
    }

    [Fact]
    public async Task ARefreshedSession_KeepsTheBindingDeliverable()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-refresh@g.in");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "refresh-token");
        using var anonymous = factory.CreateClient();
        var refreshed = await anonymous.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(owner.Session.RefreshToken),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        // The registering session is now consumed, but its family lives on in the refreshed session.
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        Assert.Equal(1, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Sent", await PushCalls.DeliveryStatusAsync(db, alert, binding));
    }

    [Fact]
    public async Task ARevokedSessionFamily_GetsNoPush_EvenIfTheBindingRemains()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-family@g.in");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "family-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        await ApprovalSql.ExecAsync(db, $"UPDATE staff_sessions SET revoked_at = now() WHERE staff_user_id = '{owner.Session.User.Id}'");

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Suppressed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
    }

    [Fact]
    public async Task AnUnregisteredToken_DeletesTheBinding()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-dead@g.in");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "dead-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        factory.PushSender.AnswerNext(PushSendOutcome.TokenInvalid);

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Failed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
        Assert.Equal(0L, await PushCalls.BindingCountAsync(db, "true"));
    }

    [Fact]
    public async Task ATransientFailure_IsRetriedAfterTheBackoff_AndSentOnce()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-retry@g.in");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "retry-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        factory.PushSender.AnswerNext(PushSendOutcome.Transient);

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Pending", await PushCalls.DeliveryStatusAsync(db, alert, binding));
        Assert.Equal(0, await PushCalls.DispatchAsync(factory)); // not due yet: the first retry waits 30 seconds

        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(1, await PushCalls.DispatchAsync(factory));
        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Equal(2, PushCalls.AttemptsFor(factory, alert).Count);
        Assert.Equal("Sent", await PushCalls.DeliveryStatusAsync(db, alert, binding));
    }

    [Fact]
    public async Task RetriesRunOut_AfterFiveTransientFailures_AndThePushIsGivenUp()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var (owner, job) = await OwnerWithJobAsync(factory, "push-giveup@g.in");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "giveup-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        factory.PushSender.AnswerNext(Enumerable.Repeat(PushSendOutcome.Transient, 10).ToArray());

        for (var run = 0; run < 8; run++)
        {
            await PushCalls.DispatchAsync(factory);
            clock.Advance(TimeSpan.FromMinutes(11));
        }

        Assert.Equal(5, PushCalls.AttemptsFor(factory, alert).Count);
        Assert.Equal("Failed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
    }

    private static async Task<(WorkshopActor Owner, Sankrav.Garage.Application.Features.Jobs.Contracts.JobDetailDto Job)> OwnerWithJobAsync(
        GarageApiFactory factory,
        string email)
    {
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", email, "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi Kumar", "KL07PD" + Random.Shared.Next(1000, 9999));
        return (owner, job);
    }
}
