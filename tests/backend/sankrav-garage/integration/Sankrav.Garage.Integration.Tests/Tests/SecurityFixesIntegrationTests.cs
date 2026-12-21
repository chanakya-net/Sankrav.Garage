using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class SecurityFixesIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task WorkshopSwitch_PreservesTokenFamilySoReplayRevokesPostSwitchSession()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        var init = await factory.Accounts.SignInAsync(factory, "Owner", "family@garage.in");
        var (wsA, sessionA) = await CreateWorkshopAsync(factory, init.AccessToken, "Bay One");
        var (wsB, sessionB) = await CreateWorkshopAsync(factory, sessionA.AccessToken, "Bay Two");

        // Switch from Bay Two to Bay One (same sign-in family)
        var switchResp = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(sessionB.RefreshToken, wsA.Id));
        Assert.Equal(HttpStatusCode.OK, switchResp.StatusCode);
        var switched = (await switchResp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
        Assert.Equal(wsA.Id, switched.ActiveWorkshop?.WorkshopId);

        // Attacker replays pre-switch refresh token -> 401 AND revokes the post-switch session too
        var replay = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(sessionB.RefreshToken, wsB.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        using var postSwitchClient = GarageApiFactory.WithBearer(factory.CreateClient(), switched.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await postSwitchClient.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(switched.RefreshToken))).StatusCode);
    }

    [Fact]
    public async Task ExpiredInvitation_AndExistingSignedOutUser_AndNoOpRoleChange_WorkOverHttp()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var ownerInit = await factory.Accounts.SignInAsync(factory, "Asha", "asha@inv.in");
        var (ws, ownerScoped) = await CreateWorkshopAsync(factory, ownerInit.AccessToken, "Apex Motors");
        using var ownerClient = GarageApiFactory.WithBearer(factory.CreateClient(), ownerScoped.AccessToken);

        // 1. Even a verified handoff cannot revive an expired invitation.
        var expiredToken = await InviteAsync(factory, ownerClient, ws.Id, "late@inv.in", WorkshopRole.Manager);
        await using (var migrator = new NpgsqlConnection(db.MigratorConnectionString))
        {
            await migrator.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "UPDATE staff_invitations SET expires_at = now() - interval '1 hour' WHERE email_normalized = 'late@inv.in'",
                migrator);
            await cmd.ExecuteNonQueryAsync();
        }

        using var expiredResp = await factory.Accounts.CompleteAsync(factory, "Late", "late@inv.in", expiredToken);
        await SyntheticAccounts.AssertDeniedAsync(expiredResp);

        // The existing account joins through a fresh, verified handoff.
        var existingUser = await factory.Accounts.SignInAsync(factory, "Meera", "meera@inv.in");
        var handoff = await InviteAsync(factory, ownerClient, ws.Id, "meera@inv.in", WorkshopRole.Manager);
        var meeraScoped = await factory.Accounts.SignInAsync(factory, "Meera", "meera@inv.in", handoff);
        Assert.Equal(existingUser.User.Id, meeraScoped.User.Id);

        // 3. Manager & Adviser HTTP RBAC + no-op role change keeps active session alive
        using var mgrClient = GarageApiFactory.WithBearer(factory.CreateClient(), meeraScoped.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await mgrClient.GetAsync($"/api/workshops/{ws.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mgrClient.GetAsync($"/api/workshops/{ws.Id}/members")).StatusCode);

        var noopRole = await ownerClient.PatchAsJsonAsync(
            $"/api/workshops/{ws.Id}/members/{meeraScoped.ActiveWorkshop!.MemberId}",
            new ChangeMemberRoleRequest(WorkshopRole.Manager));
        Assert.Equal(HttpStatusCode.OK, noopRole.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await mgrClient.GetAsync($"/api/workshops/{ws.Id}")).StatusCode);
    }

    private static async Task<(WorkshopDto Workshop, AuthSessionResponse Session)> CreateWorkshopAsync(
        GarageApiFactory factory,
        string accessToken,
        string name)
    {
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), accessToken);
        var resp = await client.PostAsJsonAsync(
            "/api/workshops",
            new WorkshopProfileRequest(name, "+919876543210", "12 Main Road"));
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var created = (await resp.Content.ReadFromJsonAsync<CreateWorkshopResponse>(GarageApiFactory.JsonOptions))!;
        return (created.Workshop, created.Session);
    }

    private static async Task<string> InviteAsync(
        GarageApiFactory factory,
        HttpClient ownerClient,
        Guid workshopId,
        string email,
        WorkshopRole role)
    {
        var resp = await ownerClient.PostAsJsonAsync(
            $"/api/workshops/{workshopId}/invitations",
            new InviteStaffRequest(email, role));
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return await factory.Accounts.HandoffAsync(factory, email);
    }
}
