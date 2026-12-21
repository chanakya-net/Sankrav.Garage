using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class AuthAndSessionIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task SignInRefreshReuseDetectionSignOut_And_ZeroSecretsInLogs()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();

        const string email = "asha.owner@garage.in";
        var session1 = await factory.Accounts.SignInAsync(factory, "Asha", email);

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
        var session3 = await factory.Accounts.SignInAsync(factory, "Asha", email);
        Assert.Equal(session1.User.Id, session3.User.Id);

        using var signedInClient = GarageApiFactory.WithBearer(factory.CreateClient(), session3!.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await signedInClient.GetAsync("/api/auth/me")).StatusCode);

        var signOutResp = await signedInClient.PostAsJsonAsync("/api/auth/sign-out", new SignOutRequest(session3.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, signOutResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedInClient.GetAsync("/api/auth/me")).StatusCode);

        // Assert log events were actually captured AND zero secrets appear in rendered text or structured properties
        Assert.NotEmpty(factory.LogSink.Events);
        string[] secrets =
        [session1.AccessToken, session1.RefreshToken, session2.RefreshToken, session3.AccessToken, session3.SignOutToken!];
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
    public async Task RemovedCredentialRoutesAreUnreachable()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var client = factory.CreateClient();
        string[] routes =
        [
            "auth/register", "auth/verify-email", "auth/resend-verification", "auth/sign-in", "auth/password-reset",
            "auth/password-reset/confirm", "invitations/accept",
        ];
        foreach (var path in routes)
        {
            using var response = await client.PostAsJsonAsync("/api/" + path, new { });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task CredentialSchemaIsAbsentAndRuntimeCannotRewriteAccountHistory()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();
        await using var command = runtime.CreateCommand();
        command.CommandText = """
            SELECT to_regclass('public.auth_verification_codes') IS NULL AND NOT EXISTS(
              SELECT FROM information_schema.columns WHERE table_schema='public' AND (
                (table_name='staff_users' AND column_name IN ('password_hash','failed_code_attempts','code_cooldown_until'))
                OR (table_name='staff_invitations' AND column_name='token_hash')))
            """;
        Assert.True(Assert.IsType<bool>(await command.ExecuteScalarAsync()));
        command.CommandText = """
            SELECT NOT EXISTS(
                SELECT FROM unnest(ARRAY['identity_reviews','identity_join_audit','identity_bindings']) AS t(name)
                WHERE has_table_privilege(name, 'DELETE') OR has_table_privilege(name, 'UPDATE'))
                AND NOT has_table_privilege('identity_links', 'DELETE')
                AND NOT has_table_privilege('identity_streams', 'DELETE')
                AND NOT has_table_privilege('identity_logout_inbox', 'UPDATE')
            """;
        Assert.True(Assert.IsType<bool>(await command.ExecuteScalarAsync()));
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

        // Refresh has one shared per-network budget across both replicas.
        for (var i = 0; i < 30; i++)
        {
            var target = i % 2 == 0 ? clientA : clientB;
            var resp = await target.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest("invalid-refresh"));
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // 31st request on instance B is rate-limited with 429 + Retry-After
        var limited = await clientB.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest("invalid-refresh"));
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
