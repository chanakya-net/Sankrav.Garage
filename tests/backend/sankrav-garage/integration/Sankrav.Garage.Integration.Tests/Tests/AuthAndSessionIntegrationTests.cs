using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class AuthAndSessionIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task RegisterVerifyRefreshReuseDetectionSignOut_And_ZeroSecretsInLogs()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        const string password = "OwnerSecretPassword!99";
        const string email = "asha.owner@garage.in";

        // Register returns uniform reply for new and existing accounts
        var reg1 = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Asha", email));
        Assert.Equal(HttpStatusCode.OK, reg1.StatusCode);
        var body1 = await reg1.Content.ReadAsStringAsync();

        var verification = await factory.EmailSender.WaitForVerificationAsync();
        var code = verification.Code;

        // Verify email and set password -> receives access + refresh token
        var verifyResp = await client.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(email, code, password));
        Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);
        var session1 = await verifyResp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions);
        Assert.NotNull(session1);

        // Register again for already-verified email returns identical body (anti-enumeration)
        var reg2 = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Asha", email));
        Assert.Equal(HttpStatusCode.OK, reg2.StatusCode);
        var body2 = await reg2.Content.ReadAsStringAsync();
        Assert.Equal(body1, body2);

        // Refresh rotates token cleanly
        var refResp = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(session1!.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refResp.StatusCode);
        var session2 = await refResp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions);
        Assert.NotNull(session2);
        Assert.NotEqual(session1.RefreshToken, session2!.RefreshToken);

        // Reusing already-rotated refresh token fails AND revokes the entire session family
        var reuseResp = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(session1.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResp.StatusCode);

        var successorAfterReuse = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(session2.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, successorAfterReuse.StatusCode);

        // Access token from revoked family is immediately rejected with 401
        using var authedClient = GarageApiFactory.WithBearer(factory.CreateClient(), session2.AccessToken);
        var meAfterRevoke = await authedClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meAfterRevoke.StatusCode);

        // Fresh sign-in works and sign-out revokes session immediately
        var signInResp = await client.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest(email, password));
        Assert.Equal(HttpStatusCode.OK, signInResp.StatusCode);
        var session3 = await signInResp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions);

        using var signedInClient = GarageApiFactory.WithBearer(factory.CreateClient(), session3!.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await signedInClient.GetAsync("/api/auth/me")).StatusCode);

        var signOutResp = await signedInClient.PostAsJsonAsync("/api/auth/sign-out", new SignOutRequest(session3.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, signOutResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedInClient.GetAsync("/api/auth/me")).StatusCode);

        // Assert log events were actually captured AND zero secrets appear in rendered text or structured properties
        Assert.NotEmpty(factory.LogSink.Events);
        string[] secrets = [password, code, session1.AccessToken, session1.RefreshToken, session2.RefreshToken, session3.AccessToken];
        foreach (var ev in factory.LogSink.Events)
        {
            var rendered = ev.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
            var propText = string.Join(" ", ev.Properties.Values.Select(v => v.ToString()));
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, rendered, StringComparison.Ordinal);
                Assert.DoesNotContain(secret, propText, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task EmailOutage_KeepsAccountAndAllowsResend_And_PasswordResetInvalidatesOldSessions()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        const string email = "outage.owner@garage.in";
        factory.EmailSender.SimulateOutage = true;

        var reg = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Owner", email));
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);
        Assert.Empty(factory.EmailSender.Verifications);

        // Mail recovers; resend sends code and user can verify and set password
        factory.EmailSender.SimulateOutage = false;
        var resend = await client.PostAsJsonAsync("/api/auth/resend-verification", new EmailOnlyRequest(email));
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        var verification = await factory.EmailSender.WaitForVerificationAsync();

        var verified = await client.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest(email, verification.Code, "OldPassword123!"));
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        var session = await verified.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions);

        // Password reset returns identical response for known and unknown emails
        var resetKnown = await client.PostAsJsonAsync("/api/auth/password-reset", new EmailOnlyRequest(email));
        var resetUnknown = await client.PostAsJsonAsync("/api/auth/password-reset", new EmailOnlyRequest("nobody@garage.in"));
        Assert.Equal(HttpStatusCode.OK, resetKnown.StatusCode);
        Assert.Equal(HttpStatusCode.OK, resetUnknown.StatusCode);
        Assert.Equal(await resetKnown.Content.ReadAsStringAsync(), await resetUnknown.Content.ReadAsStringAsync());

        var resetMsg = await factory.EmailSender.WaitForPasswordResetAsync();
        var confirm = await client.PostAsJsonAsync(
            "/api/auth/password-reset/confirm",
            new ConfirmPasswordResetRequest(email, resetMsg.Code, "BrandNewPass123!"));
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        // Prior session is immediately invalidated
        using var oldClient = GarageApiFactory.WithBearer(factory.CreateClient(), session!.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldClient.GetAsync("/api/auth/me")).StatusCode);

        // New password succeeds
        var signIn = await client.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest(email, "BrandNewPass123!"));
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
    }

    [Fact]
    public async Task DatabaseRateLimiting_EnforcesSharedLimitAcrossTwoApiInstances()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var instanceA = new GarageApiFactory(db, enableRateLimiting: true);
        await using var instanceB = new GarageApiFactory(db, enableRateLimiting: true);

        using var clientA = instanceA.CreateClient();
        using var clientB = instanceB.CreateClient();
        clientA.DefaultRequestHeaders.Add("X-Test-Peer", "203.0.113.42");
        clientB.DefaultRequestHeaders.Add("X-Test-Peer", "203.0.113.42");

        // Sign-in account limit is 8 per 900s across the shared DB
        for (var i = 0; i < 8; i++)
        {
            var target = i % 2 == 0 ? clientA : clientB;
            var resp = await target.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest("nobody@garage.in", "BadPass123!"));
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // 9th request on instance B is rate-limited with 429 + Retry-After
        var limited = await clientB.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest("nobody@garage.in", "BadPass123!"));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task ForcedException_ReturnsSafeProblemJsonWithNoExceptionText()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);

        var response = await client.GetAsync("/__test/force-error");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SECRET_FORCED_INTERNAL_FAILURE_VALUE", body, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("Internal.Unexpected", doc.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("traceId").GetString()));
    }
}
