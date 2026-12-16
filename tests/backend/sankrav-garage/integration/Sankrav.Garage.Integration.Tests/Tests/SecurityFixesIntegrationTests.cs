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
    public async Task RegistrationTakeover_BlockedInBothAttackerFirstAndVictimFirstOrders()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        // Case 1: Attacker registers victim's email first, then victim registers and sets their own password at verify.
        const string victim1 = "victim1@garage.in";
        const string victim1Pass = "VictimRealPass123!";

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Attacker", victim1))).StatusCode);
        _ = await factory.EmailSender.WaitForVerificationAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Victim One", victim1))).StatusCode);
        var victim1Code = await factory.EmailSender.WaitForVerificationAsync();

        var v1Verify = await client.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest(victim1, victim1Code.Code, victim1Pass));
        Assert.Equal(HttpStatusCode.OK, v1Verify.StatusCode);
        var v1Session = (await v1Verify.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
        Assert.Equal("Victim One", v1Session.User.DisplayName);

        // Case 2 (reverse order): Victim registers first, then attacker re-registers the same email.
        // Even if the victim enters the attacker-triggered newest code, the password is supplied at verify-email
        // so the victim ALWAYS controls the password; and the victim's original code also remains valid.
        const string victim2 = "victim2@garage.in";
        const string victim2Pass = "VictimSecondPass123!";

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Victim Two", victim2))).StatusCode);
        var originalVictimCode = await factory.EmailSender.WaitForVerificationAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Attacker Two", victim2))).StatusCode);
        _ = await factory.EmailSender.WaitForVerificationAsync();

        // Victim verifies using their original code (not cancelled by attacker) and sets their own password
        var v2Verify = await client.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest(victim2, originalVictimCode.Code, victim2Pass));
        Assert.Equal(HttpStatusCode.OK, v2Verify.StatusCode);
        var v2Session = (await v2Verify.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
        Assert.Equal("Victim Two", v2Session.User.DisplayName);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            "/api/auth/sign-in",
            new SignInRequest(victim2, victim2Pass))).StatusCode);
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
    public async Task PerAccountRateLimit_BlocksRotatingIpv6_AndSignInCannotLockOutAnotherNetwork()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, enableRateLimiting: true);

        var legit = await RegisterAndVerifyAsync(factory, "Asha", "asha@rl.in", "RealPass123!");
        Assert.NotNull(legit);

        // Password-reset account limit is 3 per hour regardless of rotating IPv6 prefixes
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

        // Sign-in: attacker rotating across /64 subnets inside one IPv6 /56 hits the same bucket and is blocked at 9th try
        for (var i = 1; i <= 8; i++)
        {
            using var attacker = factory.CreateClient();
            attacker.DefaultRequestHeaders.Add("X-Test-Peer", $"2001:db8:cafe:01{i:x2}::1");
            var resp = await attacker.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest("asha@rl.in", "WrongPass123!"));
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        using var attackerNinth = factory.CreateClient();
        attackerNinth.DefaultRequestHeaders.Add("X-Test-Peer", "2001:db8:cafe:01ff::1");
        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            (await attackerNinth.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest("asha@rl.in", "WrongPass123!"))).StatusCode);

        // Legitimate user on a different network is NOT locked out by the attacker's failed attempts
        using var garagePhone = factory.CreateClient();
        garagePhone.DefaultRequestHeaders.Add("X-Test-Peer", "198.51.100.20");
        Assert.Equal(
            HttpStatusCode.OK,
            (await garagePhone.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest("asha@rl.in", "RealPass123!"))).StatusCode);
    }

    [Fact]
    public async Task CumulativeResetCodeFailures_InvalidateCodesAndEnforceCooldown()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, enableRateLimiting: false);
        using var client = factory.CreateClient();

        const string email = "cooldown@garage.in";
        _ = await RegisterAndVerifyAsync(factory, "Owner", email, "InitPass123!");

        // Request reset code #1 and make 3 wrong guesses
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/password-reset", new EmailOnlyRequest(email))).StatusCode);
        var code1 = await factory.EmailSender.WaitForPasswordResetAsync();
        for (var i = 0; i < 3; i++)
        {
            var wrong = await client.PostAsJsonAsync(
                "/api/auth/password-reset/confirm",
                new ConfirmPasswordResetRequest(email, "000000", "NewPass123!"));
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }

        // Request reset code #2 and make 2 more wrong guesses -> cumulative 5 triggers cooldown & invalidates active codes
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/password-reset", new EmailOnlyRequest(email))).StatusCode);
        var code2 = await factory.EmailSender.WaitForPasswordResetAsync();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync(
                "/api/auth/password-reset/confirm",
                new ConfirmPasswordResetRequest(email, "000000", "NewPass123!"))).StatusCode);

        var fifth = await client.PostAsJsonAsync(
            "/api/auth/password-reset/confirm",
            new ConfirmPasswordResetRequest(email, "000000", "NewPass123!"));
        Assert.Equal(HttpStatusCode.TooManyRequests, fifth.StatusCode);
        using (var doc = JsonDocument.Parse(await fifth.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Auth.CodeCooldownActive", doc.RootElement.GetProperty("code").GetString());
        }

        // Even the real code2 is now refused during cooldown, and requesting another reset emits no new email
        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            (await client.PostAsJsonAsync(
                "/api/auth/password-reset/confirm",
                new ConfirmPasswordResetRequest(email, code2.Code, "NewPass123!"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/password-reset", new EmailOnlyRequest(email))).StatusCode);
        await Task.Delay(100);
        Assert.Empty(factory.EmailSender.PasswordResets);
        Assert.NotEqual("000000", code1.Code);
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
            new RegisterRequest(name, email))).StatusCode);
        var msg = await factory.EmailSender.WaitForVerificationAsync();
        var verify = await client.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(email, msg.Code, password));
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
