using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    public async Task PreRegistrationTakeover_IsBlockedAndVictimPasswordWins()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        const string victimEmail = "victim@garage.in";
        const string attackerPass = "AttackerPass123!";
        const string victimPass = "VictimRealPass123!";

        // Attacker registers victim's email first
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Attacker", victimEmail, attackerPass))).StatusCode);
        Assert.True(factory.EmailSender.Verifications.TryDequeue(out var attackerCode));

        // Victim registers later with their own password
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Victim", victimEmail, victimPass))).StatusCode);
        Assert.True(factory.EmailSender.Verifications.TryDequeue(out var victimCode));

        // Attacker's old code was invalidated
        var oldCodeResp = await client.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest(victimEmail, attackerCode!.Code));
        Assert.Equal(HttpStatusCode.BadRequest, oldCodeResp.StatusCode);

        // Victim verifies with their fresh code
        var verifyResp = await client.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest(victimEmail, victimCode!.Code));
        Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);

        // Attacker's password fails; victim's password succeeds
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(
            "/api/auth/sign-in",
            new SignInRequest(victimEmail, attackerPass))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/sign-in",
            new SignInRequest(victimEmail, victimPass))).StatusCode);
    }

    [Fact]
    public async Task WorkshopSwitch_PreservesTokenFamilySoReplayRevokesPostSwitchSession()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        var init = await RegisterAndVerifyAsync(factory, "Owner", "family@garage.in", "FamilyPass123!");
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
    public async Task PerAccountRateLimit_BlocksRotatingIpv6Addresses()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, enableRateLimiting: true);

        // Password-reset account limit is 3 per 15m regardless of rotating IPv6 /48 prefixes
        for (var i = 1; i <= 3; i++)
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Test-Peer", $"2001:db8:{i}::1");
            var resp = await client.PostAsJsonAsync("/api/auth/password-reset", new EmailOnlyRequest("target@garage.in"));
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        using var fourth = factory.CreateClient();
        fourth.DefaultRequestHeaders.Add("X-Test-Peer", "2001:db8:99::1");
        var limited = await fourth.PostAsJsonAsync("/api/auth/password-reset", new EmailOnlyRequest("target@garage.in"));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task ExpiredInvitation_AndExistingSignedOutUser_AndNoOpRoleChange_WorkOverHttp()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var ownerInit = await RegisterAndVerifyAsync(factory, "Asha", "asha@inv.in", "OwnerPass123!");
        var (ws, ownerScoped) = await CreateWorkshopAsync(factory, ownerInit.AccessToken, "Apex Motors");
        using var ownerClient = GarageApiFactory.WithBearer(factory.CreateClient(), ownerScoped.AccessToken);

        // 1. Expired invitation via HTTP returns 409 Invitation.InvalidOrExpired
        var expiredToken = await InviteAsync(factory, ownerClient, ws.Id, "late@inv.in", WorkshopRole.Manager);
        await using (var migrator = new NpgsqlConnection(db.MigratorConnectionString))
        {
            await migrator.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "UPDATE staff_invitations SET expires_at = now() - interval '1 hour' WHERE email_normalized = 'late@inv.in'",
                migrator);
            await cmd.ExecuteNonQueryAsync();
        }

        using var anon = factory.CreateClient();
        var expiredResp = await anon.PostAsJsonAsync(
            "/api/invitations/accept",
            new AcceptInvitationRequest(expiredToken, "Late", "LatePass123!"));
        Assert.Equal(HttpStatusCode.Conflict, expiredResp.StatusCode);
        using (var doc = JsonDocument.Parse(await expiredResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Invitation.InvalidOrExpired", doc.RootElement.GetProperty("code").GetString());
        }

        // 2. Existing signed-out user gets 401 Invitation.SignInRequired, then succeeds once signed in
        var existingUser = await RegisterAndVerifyAsync(factory, "Meera", "meera@inv.in", "MeeraPass123!");
        var meeraToken = await InviteAsync(factory, ownerClient, ws.Id, "meera@inv.in", WorkshopRole.Manager);
        var unauthAccept = await anon.PostAsJsonAsync("/api/invitations/accept", new AcceptInvitationRequest(meeraToken));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthAccept.StatusCode);
        using (var doc = JsonDocument.Parse(await unauthAccept.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Invitation.SignInRequired", doc.RootElement.GetProperty("code").GetString());
        }

        using var meeraClient = GarageApiFactory.WithBearer(factory.CreateClient(), existingUser.AccessToken);
        var authedAccept = await meeraClient.PostAsJsonAsync("/api/invitations/accept", new AcceptInvitationRequest(meeraToken));
        Assert.Equal(HttpStatusCode.OK, authedAccept.StatusCode);
        var meeraScoped = (await authedAccept.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;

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

    private static async Task<AuthSessionResponse> RegisterAndVerifyAsync(
        GarageApiFactory factory,
        string name,
        string email,
        string password)
    {
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest(name, email, password))).StatusCode);
        Assert.True(factory.EmailSender.Verifications.TryDequeue(out var msg));
        var verify = await client.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(email, msg!.Code));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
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
        Assert.True(factory.EmailSender.Invitations.TryDequeue(out var inv));
        return inv!.InvitationToken;
    }
}
