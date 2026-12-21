using Npgsql;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Stage 3 push dispatch under failure: one workshop's failure does not stop the others, claims abandoned mid-send
/// are ended (never resent), read alerts are not pushed, a refused token only removes the binding that still holds
/// it, and a delivery can only point at an alert of its own workshop.
/// </summary>
[Collection("Garage Integration")]
public sealed class PushDispatchResilienceIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task OneWorkshopFailing_DoesNotStopTheOtherWorkshopsPushes()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var broken = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-iso-a@g.in", "Apex Motors");
        var healthy = await actors.CreateOwnerWithWorkshopAsync("Bala", "push-iso-b@g.in", "Bala Motors");
        var brokenJob = await GarageActors.OpenJobAsync(broken.Client, "Ravi", "KL07PI0001");
        var healthyJob = await GarageActors.OpenJobAsync(healthy.Client, "Ravi", "KL07PI0002");
        await PushCalls.RegisterPhoneAsync(broken, "iso-token-a");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(healthy, "iso-token-b");
        var stuck = await PushCalls.InsertAlertAsync(db, broken.Workshop.Id, brokenJob.Id, broken.MemberId);
        var alert = await PushCalls.InsertAlertAsync(db, healthy.Workshop.Id, healthyJob.Id, healthy.MemberId);
        await ApprovalSql.ExecAsync(db, FailAlertUpdatesSql(broken.Workshop.Id));

        Assert.Equal(1, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Sent", await PushCalls.DeliveryStatusAsync(db, alert, binding));
        Assert.Equal(1L, await ApprovalSql.CountAsync(db, $"SELECT count(*) FROM staff_alerts WHERE id = '{stuck}' AND push_pending"));
    }

    [Fact]
    public async Task AClaimAbandonedMidSend_IsEndedAfterTheLease_AndNeverSentAgain()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-stale@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07PS0001");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "stale-token");
        var abandoned = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        var inFlight = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        await ApprovalSql.ExecAsync(db, ClaimedSql(owner, abandoned, binding, "20 minutes"));
        await ApprovalSql.ExecAsync(db, ClaimedSql(owner, inFlight, binding, "1 minute"));

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Empty(factory.PushSender.Attempts);
        Assert.Equal("Failed", await PushCalls.DeliveryStatusAsync(db, abandoned, binding));
        Assert.Equal("Abandoned", await PushCalls.DeliveryOutcomeAsync(db, abandoned, binding));
        Assert.Equal("Sending", await PushCalls.DeliveryStatusAsync(db, inFlight, binding));
    }

    [Fact]
    public async Task AnAlertAlreadyRead_IsNotPushed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-read@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07PR0001");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "read-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        await ApprovalSql.ExecAsync(db, $"UPDATE staff_alerts SET read_at = now() WHERE id = '{alert}'");

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Empty(factory.PushSender.Attempts);
        Assert.Equal("Suppressed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
        Assert.Equal("AlertRead", await PushCalls.DeliveryOutcomeAsync(db, alert, binding));
    }

    [Fact]
    public async Task ATokenRefusedAfterTheBindingRotatedItsToken_KeepsTheRotatedBinding()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-rotate@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07PT0001");
        var (installation, binding) = await PushCalls.RegisterPhoneAsync(owner, "token-before-rotation");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
        factory.PushSender.AnswerNext(PushSendOutcome.TokenInvalid);

        // While the old token is being refused, the phone re-registers the same binding with its new token.
        factory.PushSender.DuringSend = async _ =>
        {
            var rotated = await PushCalls.RegisterAsync(owner.Client, owner.Workshop.Id, installation, binding, "token-after-rotation");
            Assert.Equal(System.Net.HttpStatusCode.NoContent, rotated.StatusCode);
        };

        Assert.Equal(0, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Failed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"binding_id = '{binding}' AND token = 'token-after-rotation'"));
    }

    [Fact]
    public async Task ADelivery_CanOnlyPointAtAnAlertOfItsOwnWorkshop()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-fk@g.in", "Apex Motors");
        var other = await actors.CreateOwnerWithWorkshopAsync("Bala", "push-fkb@g.in", "Bala Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07PF0002");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);

        var crossed = await Assert.ThrowsAsync<PostgresException>(() => ApprovalSql.ExecAsync(
            db,
            "INSERT INTO push_deliveries (workshop_id, alert_id, binding_id, member_id, status, attempts, next_attempt_at, " +
            $"created_at, updated_at) VALUES ('{other.Workshop.Id}', '{alert}', '{Guid.NewGuid()}', '{other.MemberId}', " +
            "'Pending', 0, now(), now(), now())"));
        Assert.Equal("23503", crossed.SqlState);
    }

    [Fact]
    public async Task AFullClaimOfSuppressedRows_DoesNotStallTheLiveOnesBehindIt()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-stall@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07PS0002");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "stall-token");

        // A whole claim's worth of older due rows whose alerts were already read: every one of them is suppressed.
        for (var i = 0; i < 10; i++)
        {
            var read = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);
            var markRead = $"UPDATE staff_alerts SET read_at = now() WHERE id = '{read}'; ";
            await ApprovalSql.ExecAsync(db, markRead + DueSql(owner, read, binding));
        }

        var live = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);

        Assert.Equal(1, await PushCalls.DispatchAsync(factory));
        Assert.Equal("Sent", await PushCalls.DeliveryStatusAsync(db, live, binding));
        Assert.Equal(10L, await ApprovalSql.CountAsync(db, "SELECT count(*) FROM push_deliveries WHERE outcome = 'AlertRead'"));
    }

    [Fact]
    public async Task AResultForAClaimEndedMeanwhile_DoesNotOverwriteIt()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-ended@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07PE0001");
        var (_, binding) = await PushCalls.RegisterPhoneAsync(owner, "ended-token");
        var alert = await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, owner.MemberId);

        // Another replica's sweep ends the claim while the push is in flight.
        factory.PushSender.DuringSend = _ => ApprovalSql.ExecAsync(
            db,
            $"UPDATE push_deliveries SET status = 'Failed', outcome = 'Abandoned' WHERE alert_id = '{alert}'");

        await PushCalls.DispatchAsync(factory);
        Assert.Equal("Failed", await PushCalls.DeliveryStatusAsync(db, alert, binding));
        Assert.Equal("Abandoned", await PushCalls.DeliveryOutcomeAsync(db, alert, binding));
    }

    [Fact]
    public async Task TokensRefusedInOneBatch_DeleteEachRefusedBinding_AndKeepTheOthers()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-refused@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07PX0001");
        var adviser = await actors.AddStaffAsync(owner, "Nila", "push-refused-a@g.in", Sankrav.Garage.Domain.Enums.WorkshopRole.Adviser);
        var other = await actors.AddStaffAsync(owner, "Tara", "push-refused-t@g.in", Sankrav.Garage.Domain.Enums.WorkshopRole.Adviser);
        foreach (var actor in new[] { owner, adviser, other })
        {
            await PushCalls.RegisterPhoneAsync(actor, $"refused-{actor.MemberId}");
            await PushCalls.InsertAlertAsync(db, owner.Workshop.Id, job.Id, actor.MemberId);
        }

        factory.PushSender.AnswerNext(PushSendOutcome.TokenInvalid, PushSendOutcome.Sent, PushSendOutcome.TokenInvalid);

        Assert.Equal(1, await PushCalls.DispatchAsync(factory));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, "true"));
        Assert.Equal(2L, await ApprovalSql.CountAsync(db, "SELECT count(*) FROM push_deliveries WHERE outcome = 'TokenInvalid'"));
    }

    /// <summary>A planned alert with a Pending push that has been due for an hour.</summary>
    private static string DueSql(WorkshopActor owner, Guid alertId, Guid bindingId) =>
        $"UPDATE staff_alerts SET push_pending = false WHERE id = '{alertId}'; " +
        "INSERT INTO push_deliveries (workshop_id, alert_id, binding_id, member_id, status, attempts, next_attempt_at, " +
        $"created_at, updated_at) VALUES ('{owner.Workshop.Id}', '{alertId}', '{bindingId}', '{owner.MemberId}', " +
        "'Pending', 0, now() - interval '1 hour', now() - interval '1 hour', now() - interval '1 hour');";

    /// <summary>Fault injection: any update of this workshop's alerts fails, so planning it throws.</summary>
    private static string FailAlertUpdatesSql(Guid workshopId) =>
        "CREATE FUNCTION test_fail_alert_update() RETURNS trigger LANGUAGE plpgsql AS " +
        "$$ BEGIN RAISE EXCEPTION 'injected failure'; END $$; " +
        "CREATE TRIGGER test_fail_alert_update BEFORE UPDATE ON staff_alerts FOR EACH ROW " +
        $"WHEN (OLD.workshop_id = '{workshopId}') EXECUTE FUNCTION test_fail_alert_update();";

    /// <summary>A planned alert whose push was claimed (Sending) the given interval ago and never recorded.</summary>
    private static string ClaimedSql(WorkshopActor owner, Guid alertId, Guid bindingId, string ago) =>
        $"UPDATE staff_alerts SET push_pending = false WHERE id = '{alertId}'; " +
        "INSERT INTO push_deliveries (workshop_id, alert_id, binding_id, member_id, status, attempts, next_attempt_at, " +
        $"created_at, updated_at) VALUES ('{owner.Workshop.Id}', '{alertId}', '{bindingId}', '{owner.MemberId}', " +
        $"'Sending', 1, now() - interval '{ago}', now() - interval '{ago}', now() - interval '{ago}');";
}
