using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>
/// Stage 3 push registration: POST and DELETE /api/devices/push-token. Who registers always comes from the session;
/// one binding per installation and per token; a delete removes only the binding it names.
/// </summary>
[Collection("Garage Integration")]
public sealed class PushRegistrationIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task Register_Answers204_AndAnIdenticalReplayIs204WithOneBinding()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-reg1@g.in", "Apex Motors");
        var installation = Guid.NewGuid();
        var binding = Guid.NewGuid();

        var first = await PushCalls.RegisterAsync(owner.Client, owner.Workshop.Id, installation, binding, "fcm-token-1");
        var replay = await PushCalls.RegisterAsync(owner.Client, owner.Workshop.Id, installation, binding, "fcm-token-1");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"installation_id = '{installation}'"));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(
            db,
            $"binding_id = '{binding}' AND member_id = '{owner.MemberId}' " +
            $"AND workshop_id = '{owner.Workshop.Id}' AND platform = 'Android'"));
    }

    [Fact]
    public async Task Register_ForAWorkshopOtherThanTheSessions_IsRefusedAsWorkshopMismatch()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-reg2@g.in", "Apex Motors");
        var other = await actors.CreateOwnerWithWorkshopAsync("Bala", "push-reg2b@g.in", "Bala Motors");

        foreach (var workshopId in new[] { other.Workshop.Id, Guid.NewGuid() })
        {
            var refused = await PushCalls.RegisterAsync(owner.Client, workshopId, Guid.NewGuid(), Guid.NewGuid(), "fcm-x");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("Push.WorkshopMismatch", await WorkCalls.ErrorCodeAsync(refused));
        }

        // A signed-in user with no workshop yet has nothing to register for.
        var noWorkshop = await actors.RegisterAndVerifyAsync("Chitra", "push-reg2c@g.in");
        using var bare = GarageApiFactory.WithBearer(factory.CreateClient(), noWorkshop.AccessToken);
        var bareRefused = await PushCalls.RegisterAsync(bare, owner.Workshop.Id, Guid.NewGuid(), Guid.NewGuid(), "fcm-y");
        Assert.Equal(HttpStatusCode.Forbidden, bareRefused.StatusCode);
        Assert.Equal(0L, await PushCalls.BindingCountAsync(db, "true"));
    }

    [Fact]
    public async Task Register_WithABadBody_IsRefusedWithPushValidationCodes()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-reg3@g.in", "Apex Motors");
        var w = owner.Workshop.Id;

        var cases = new (Task<HttpResponseMessage> Call, string Code)[]
        {
            (PushCalls.RegisterAsync(owner.Client, w, Guid.NewGuid(), Guid.NewGuid(), "   "), "Push.InvalidToken"),
            (PushCalls.RegisterAsync(owner.Client, w, Guid.NewGuid(), Guid.NewGuid(), new string('t', 4097)), "Push.InvalidToken"),
            (PushCalls.RegisterAsync(owner.Client, w, Guid.NewGuid(), Guid.NewGuid(), "fcm\0token"), "Push.InvalidToken"),
            (PushCalls.RegisterAsync(owner.Client, w, Guid.NewGuid(), Guid.NewGuid(), "fcm token"), "Push.InvalidToken"),
            (PushCalls.RegisterAsync(owner.Client, w, Guid.NewGuid(), Guid.NewGuid(), "fcm", "iOS"), "Push.UnsupportedPlatform"),
            (PushCalls.RegisterAsync(owner.Client, w, Guid.Empty, Guid.NewGuid(), "fcm"), "Push.InvalidInstallation"),
            (PushCalls.RegisterAsync(owner.Client, w, Guid.NewGuid(), Guid.Empty, "fcm"), "Push.InvalidBinding"),
        };
        foreach (var (call, code) in cases)
        {
            var response = await call;
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(code, await WorkCalls.ErrorCodeAsync(response));
        }

        Assert.Equal(0L, await PushCalls.BindingCountAsync(db, "true"));
    }

    [Fact]
    public async Task Register_AfterTheMemberIsRemovedOrSignsOut_IsRefusedAndSavesNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-reg4@g.in", "Apex Motors");
        var removed = await actors.AddStaffAsync(owner, "Manu", "push-reg4m@g.in", WorkshopRole.Mechanic);
        var signedOut = await actors.AddStaffAsync(owner, "Nila", "push-reg4n@g.in", WorkshopRole.Adviser);

        var remove = await owner.Client.DeleteAsync($"/api/workshops/{owner.Workshop.Id}/members/{removed.MemberId}");
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        var signOut = await signedOut.Client.PostAsJsonAsync(
            "/api/auth/sign-out",
            new SignOutRequest(signedOut.Session.RefreshToken),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);

        foreach (var actor in new[] { removed, signedOut })
        {
            var refused = await PushCalls.RegisterAsync(actor.Client, owner.Workshop.Id, Guid.NewGuid(), Guid.NewGuid(), "fcm-z");
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        }

        Assert.Equal(0L, await PushCalls.BindingCountAsync(db, "true"));
    }

    [Fact]
    public async Task Register_AfterARefresh_WithTheOldAccessToken_IsRefused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-reg5@g.in", "Apex Motors");
        using var anonymous = factory.CreateClient();
        var refreshed = await anonymous.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(owner.Session.RefreshToken),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        var stale = await PushCalls.RegisterAsync(owner.Client, owner.Workshop.Id, Guid.NewGuid(), Guid.NewGuid(), "fcm-old");
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal(0L, await PushCalls.BindingCountAsync(db, "true"));
    }

    [Fact]
    public async Task Register_TheSameInstallationOrTokenForAnotherAccount_ReplacesTheEarlierBindingInAnyWorkshop()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var asha = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-reg6@g.in", "Apex Motors");
        var bala = await actors.CreateOwnerWithWorkshopAsync("Bala", "push-reg6b@g.in", "Bala Motors");
        var (installation, _) = await PushCalls.RegisterPhoneAsync(asha, "shared-phone-token");

        // Bala signs in on the same phone (same installation, new token): Asha's binding in her workshop is gone.
        var balaBinding = Guid.NewGuid();
        var taken = await PushCalls.RegisterAsync(bala.Client, bala.Workshop.Id, installation, balaBinding, "shared-phone-token-2");
        Assert.Equal(HttpStatusCode.NoContent, taken.StatusCode);
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"installation_id = '{installation}'"));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"binding_id = '{balaBinding}' AND workshop_id = '{bala.Workshop.Id}'"));

        // The same FCM token arriving from another installation also moves: a token belongs to one device.
        var (_, ashaAgain) = await PushCalls.RegisterPhoneAsync(asha, "shared-phone-token-2");
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, "true"));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"binding_id = '{ashaAgain}' AND member_id = '{asha.MemberId}'"));
    }

    [Fact]
    public async Task Register_ABindingIdAlreadyUsedByAnotherInstallation_IsABindingConflict()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-reg10@g.in", "Apex Motors");
        var (installation, binding) = await PushCalls.RegisterPhoneAsync(owner, "conflict-token-1");

        var conflict = await PushCalls.RegisterAsync(owner.Client, owner.Workshop.Id, Guid.NewGuid(), binding, "conflict-token-2");

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("Push.BindingConflict", await WorkCalls.ErrorCodeAsync(conflict));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, "true"));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"binding_id = '{binding}' AND installation_id = '{installation}'"));
    }

    [Fact]
    public async Task ConcurrentRegistrationsForOneInstallation_LeaveExactlyOneBinding()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "push-reg7@g.in", "Apex Motors");
        var installation = Guid.NewGuid();

        var calls = Enumerable.Range(0, 8).Select(i =>
            PushCalls.RegisterAsync(owner.Client, owner.Workshop.Id, installation, Guid.NewGuid(), $"race-token-{i}"));
        var responses = await Task.WhenAll(calls);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, "true"));
    }

    [Fact]
    public async Task Unregister_RemovesOnlyTheNamedBindingOfTheCallersSessionFamily()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-reg8@g.in", "Apex Motors");
        var stranger = await actors.CreateOwnerWithWorkshopAsync("Bala", "push-reg8b@g.in", "Bala Motors");
        var installation = Guid.NewGuid();
        var oldBinding = Guid.NewGuid();
        var newBinding = Guid.NewGuid();
        var w = owner.Workshop.Id;
        var registerOld = await PushCalls.RegisterAsync(owner.Client, w, installation, oldBinding, "t-old");
        var registerNew = await PushCalls.RegisterAsync(owner.Client, w, installation, newBinding, "t-new");
        Assert.Equal(HttpStatusCode.NoContent, registerOld.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, registerNew.StatusCode);

        // A delayed delete for the old binding, and another account naming the new one: both 204, nothing removed.
        Assert.Equal(HttpStatusCode.NoContent, (await PushCalls.UnregisterAsync(owner.Client, installation, oldBinding)).StatusCode);
        var strangerDelete = await PushCalls.UnregisterAsync(stranger.Client, installation, newBinding);
        Assert.Equal(HttpStatusCode.NoContent, strangerDelete.StatusCode);
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"binding_id = '{newBinding}'"));

        // The same account on another phone (another session family) cannot remove it either.
        var otherPhone = await actors.SignInOnNewPhoneAsync(owner, "push-reg8@g.in");
        var otherDelete = await PushCalls.UnregisterAsync(otherPhone.Client, installation, newBinding);
        Assert.Equal(HttpStatusCode.NoContent, otherDelete.StatusCode);
        Assert.Equal(1L, await PushCalls.BindingCountAsync(db, $"binding_id = '{newBinding}'"));

        Assert.Equal(HttpStatusCode.NoContent, (await PushCalls.UnregisterAsync(owner.Client, installation, newBinding)).StatusCode);
        Assert.Equal(0L, await PushCalls.BindingCountAsync(db, "true"));
    }

    [Fact]
    public async Task Unregister_WorksWithoutAnActiveWorkshop_AndNeedsSigningIn()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var noWorkshop = await new GarageActors(factory).RegisterAndVerifyAsync("Chitra", "push-reg9@g.in");
        using var bare = GarageApiFactory.WithBearer(factory.CreateClient(), noWorkshop.AccessToken);
        using var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NoContent, (await PushCalls.UnregisterAsync(bare, Guid.NewGuid(), Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PushCalls.UnregisterAsync(anonymous, Guid.NewGuid(), Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task RuntimeRole_ScopedToOneWorkshop_CannotReadOrChangeAnotherWorkshopsPushRows()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var a = await actors.CreateOwnerWithWorkshopAsync("Asha", "push-rls@g.in", "Apex Motors");
        var b = await actors.CreateOwnerWithWorkshopAsync("Bala", "push-rlsb@g.in", "Bala Motors");
        await PushCalls.RegisterPhoneAsync(a, "rls-token-a");
        await PushCalls.RegisterPhoneAsync(b, "rls-token-b");
        var jobB = await GarageActors.OpenJobAsync(b.Client, "Ravi", "KL07PU0001");
        var alertB = await PushCalls.InsertAlertAsync(db, b.Workshop.Id, jobB.Id, b.MemberId);
        await PushCalls.DispatchAsync(factory);
        Assert.Equal(1L, await ApprovalSql.CountAsync(db, $"SELECT count(*) FROM push_deliveries WHERE alert_id = '{alertB}'"));

        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();
        await PushRls.AssertFailClosedAsync(runtime);
        await PushRls.AssertOtherWorkshopHiddenAsync(runtime, a.Workshop.Id, b.Workshop.Id, b.MemberId);

        // A second alert, not yet planned: only the dispatcher's scan (no workshop, cutoff set) lists it, read only.
        await PushCalls.InsertAlertAsync(db, b.Workshop.Id, jobB.Id, b.MemberId);
        await PushRls.AssertDispatchScanIsReadOnlyAsync(runtime, b.Workshop.Id);
    }
}
