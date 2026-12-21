using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Sankrav.Identity.AspNetCore;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class IdentityBrowserTests(SharedPostgresFixture postgres)
{
    private const string Root = "/api/identity/";
    private const string Finish = Root + "app/complete";
    private const string Email = "person@garage.in";
    private const string Origin = "https://garage.sankrav.test";

    [Fact]
    public async Task OnlyDocumentedIdentityRoutesAreMappedAndThePublicListenerHidesReceivers()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        Assert.All(endpoints.Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is null), e =>
        {
            var path = "/" + e.RoutePattern.RawText!.TrimStart('/');
            Assert.True(path.StartsWith(Root, StringComparison.Ordinal)
                || path.StartsWith("/internal/identity/", StringComparison.Ordinal));
        });
        var routes = endpoints
            .SelectMany(e => e.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods,
                (e, verb) => (Verb: verb, Path: "/" + e.RoutePattern.RawText!.TrimStart('/')))
            .Where(r => r.Path.StartsWith(Root, StringComparison.Ordinal)
                || r.Path.StartsWith("/internal/identity/", StringComparison.Ordinal))
            .Select(r => $"{r.Verb} {r.Path}").Order(StringComparer.Ordinal).ToArray();
        string[] expected =
        [
            "GET /api/identity/bootstrap",
            "GET /api/identity/callback",
            "POST /api/identity/app/bind",
            "POST /api/identity/app/complete",
            "POST /api/identity/app/start",
            "POST /api/identity/complete",
            "POST /api/identity/invitation",
            "POST /api/identity/start",
            "POST /internal/identity/backchannel-logout",
            "POST /internal/identity/events",
        ];
        Assert.Equal(expected, routes);
        foreach (var target in new[] { "events", "backchannel-logout" })
        {
            using var response = await browser.PostAsync("/internal/identity/" + target, null);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task WrongTabCannotTakeTheProofAndSuccessfulCompletionCannotBeReplayed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var (tabSecret, path) = await factory.Accounts.StartAsync(browser, "Asha", Email);
        await SyntheticAccounts.CallbackAsync(browser, path);
        using var wrong = await browser.PostAsJsonAsync(Root + "complete", new { tabSecret = RandomToken() });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        using var correct = await browser.PostAsJsonAsync(Root + "complete", new { tabSecret });
        Assert.Equal("signed-in", (await ReadAsync(correct)).GetProperty("outcome").GetString());
        using var replay = await browser.PostAsJsonAsync(Root + "complete", new { tabSecret });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        using var callbackReplay = await browser.GetAsync(path);
        Assert.Equal("/sign-in?error=identity", callbackReplay.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task TwoReplicasRaceToClaimAndConsumeEachOpaqueBrowserAttemptExactlyOnce()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var first = new GarageApiFactory(db);
        await using var second = new GarageApiFactory(db);
        await using var one = first.Services.CreateAsyncScope();
        await using var two = second.Services.CreateAsyncScope();
        var a = one.ServiceProvider.GetRequiredService<IIdentityAttemptStore>();
        var b = two.ServiceProvider.GetRequiredService<IIdentityAttemptStore>();
        var now = DateTimeOffset.UtcNow;
        var key = RandomToken();
        await a.CreateAsync(key, "attempt", now.AddMinutes(5), default);
        var claims = await Task.WhenAll(a.ClaimAsync(key, now, default), b.ClaimAsync(key, now, default));
        Assert.Single(claims, claim => claim == "attempt");
        Assert.Single(claims, claim => claim is null);
        Assert.True(await b.StageAsync(key, "proof", now.AddMinutes(2), default));
        Assert.False(await a.StageAsync(key, "replacement", now.AddMinutes(2), default));
        var takes = await Task.WhenAll(a.TakeAsync(key, now, default), b.TakeAsync(key, now, default));
        Assert.Single(takes, proof => proof == "proof");
        Assert.Single(takes, proof => proof is null);
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = "SELECT payload IS NULL FROM identity_attempts WHERE handle=@key";
        query.Parameters.AddWithValue("key", key);
        Assert.True(Assert.IsType<bool>(await query.ExecuteScalarAsync()));
    }

    [Theory]
    [InlineData("state")]
    [InlineData("issuer")]
    [InlineData("late")]
    [InlineData("duplicate")]
    public async Task InvalidCallbackCannotCreateOrExposeASession(string failure)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var (tabSecret, path) = await factory.Accounts.StartAsync(browser, "Asha", Email);
        if (failure == "late")
        {
            clock.Advance(TimeSpan.FromMinutes(6));
        }

        var callback = failure switch
        {
            "state" => path.Replace("state=", "state=bad", StringComparison.Ordinal),
            "issuer" => path.Replace("accounts.", "other.", StringComparison.Ordinal),
            "duplicate" => path + "&code=another",
            _ => path,
        };
        using var rejected = await browser.GetAsync(callback);
        Assert.Equal(HttpStatusCode.SeeOther, rejected.StatusCode);
        Assert.Equal("/sign-in?error=identity", rejected.Headers.Location?.OriginalString);
        using var completion = await browser.PostAsJsonAsync(Root + "complete", new { tabSecret });
        Assert.Equal(HttpStatusCode.Unauthorized, completion.StatusCode);
        Assert.Equal(0, factory.Accounts.StatusCalls);
    }

    [Fact]
    public async Task MissingCsrfAndWrongOriginAreRejectedBeforeStartingOrBinding()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        browser.DefaultRequestHeaders.Remove("X-CSRF");
        foreach (var path in new[] { "start", "invitation", "complete", "app/bind" })
        {
            using var response = await browser.PostAsJsonAsync(Root + path, new { attempt = RandomToken() });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        browser.DefaultRequestHeaders.Remove("Origin");
        browser.DefaultRequestHeaders.Add("Origin", "https://another.test");
        using var crossOrigin = await browser.PostAsJsonAsync(Root + "start", new { tabDigest = RandomToken(), returnPage = "/app" });
        Assert.Equal(HttpStatusCode.BadRequest, crossOrigin.StatusCode);
        Assert.Equal(0, factory.Accounts.StatusCalls);
    }

    [Fact]
    public async Task BrowserAndAppIssueSeparateSessionsForTheSameStaffMemberAndOnlyOneReplicaConsumesTheAppReturn()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        await using var replica = new GarageApiFactory(db);
        var web = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        var finish = await StageAsync(factory);
        using var one = await SyntheticAccounts.BrowserAsync(factory);
        using var two = await SyntheticAccounts.BrowserAsync(replica);
        var results = await Task.WhenAll(CompleteAsync(one, finish), CompleteAsync(two, finish));
        var accepted = Assert.Single(results, result => result.GetProperty("outcome").GetString() == "signed-in");
        AssertRestart(Assert.Single(results, result => result.GetProperty("outcome").GetString() == "restart"));
        AssertRestart(await CompleteAsync(one, finish));
        var session = accepted.GetProperty("session");
        Assert.Equal(web.User.Id, session.GetProperty("user").GetProperty("id").GetGuid());
        Assert.NotEqual(web.SessionId, session.GetProperty("sessionId").GetGuid());
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT count(*) = 2 AND count(DISTINCT identity_link_id) = 1
              AND count(*) FILTER (WHERE channel='android' AND installation_id=@installation) = 1
              AND count(*) FILTER (WHERE channel='web' AND installation_id IS NULL) = 1
            FROM staff_sessions
            """;
        query.Parameters.AddWithValue("installation", finish.InstallationId);
        Assert.True(Assert.IsType<bool>(await query.ExecuteScalarAsync()));
    }

    [Theory]
    [InlineData("verifier")]
    [InlineData("installation")]
    [InlineData("code")]
    [InlineData("expired")]
    [InlineData("contact")]
    public async Task FailedAppProofBurnsTheAttempt(string failure)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var finish = await StageAsync(factory);
        using var client = await SyntheticAccounts.BrowserAsync(factory);
        if (failure == "expired")
        {
            clock.Advance(TimeSpan.FromSeconds(61));
        }
        if (failure == "contact")
        {
            factory.Accounts.ContactVersion++;
        }

        var attempt = failure switch
        {
            "verifier" => finish with { Verifier = RandomToken() },
            "installation" => finish with { InstallationId = Guid.NewGuid() },
            "code" => finish with { ReturnCode = RandomToken() },
            _ => finish,
        };
        AssertRestart(await CompleteAsync(client, attempt));
        AssertRestart(await CompleteAsync(client, finish));
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT consumed IS NOT NULL AND code IS NULL AND payload IS NULL AND challenge=''
              AND NOT EXISTS(SELECT FROM staff_sessions) FROM identity_app_attempts
            """;
        Assert.True(Assert.IsType<bool>(await query.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task UnboundAndExpiredAppAttemptsNeverReturnSessions()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var start = new AppStart("unknown", RandomToken(), Guid.NewGuid(), false);
        using var bad = await browser.PostAsJsonAsync(Root + "app/start", start);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var good = await browser.PostAsJsonAsync(Root + "app/start", start with { Channel = "android" });
        var attempt = (await ReadAsync(good)).GetProperty("attempt").GetString();
        var (tabSecret, path) = await factory.Accounts.StartAsync(browser, "Asha", Email, flow: BrowserFlow.SharedApp);
        await SyntheticAccounts.CallbackAsync(browser, path);
        using var completion = await browser.PostAsJsonAsync(Root + "complete", new { tabSecret });
        AssertRestart(await ReadAsync(completion));
        clock.Advance(TimeSpan.FromMinutes(5));
        using var late = await browser.PostAsJsonAsync(Root + "app/bind", new { attempt });
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedAppCannotStageAfterBindingReplacementOrMissingSharedDeviceFlag(bool replaceBinding)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        await StartAndBindAsync(browser);
        var flow = replaceBinding ? BrowserFlow.SharedApp : BrowserFlow.App;
        var (tabSecret, path) = await factory.Accounts.StartAsync(browser, "Asha", Email, flow: flow);
        if (replaceBinding)
        {
            await StartAndBindAsync(browser);
        }

        await SyntheticAccounts.CallbackAsync(browser, path);
        using var completion = await browser.PostAsJsonAsync(Root + "complete", new { tabSecret });
        AssertRestart(await ReadAsync(completion));
    }

    private static async Task<AppFinish> StageAsync(GarageApiFactory factory)
    {
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var pending = await StartAndBindAsync(browser);
        var (tabSecret, path) = await factory.Accounts.StartAsync(browser, "Asha", Email, flow: BrowserFlow.SharedApp);
        await SyntheticAccounts.CallbackAsync(browser, path);
        using var completion = await browser.PostAsJsonAsync(Root + "complete", new { tabSecret });
        var staged = await ReadAsync(completion);
        Assert.Equal("app-return", staged.GetProperty("outcome").GetString());
        Assert.True(!staged.TryGetProperty("session", out var session) || session.ValueKind == JsonValueKind.Null);
        var link = new Uri(staged.GetProperty("returnUrl").GetString()!);
        Assert.Equal(Origin + "/app-return/android", link.GetLeftPart(UriPartial.Query));
        Assert.Equal(44, link.Fragment.Length);
        return pending with { ReturnCode = link.Fragment[1..] };
    }

    internal static async Task<AppFinish> StartAndBindAsync(HttpClient browser)
    {
        var verifier = RandomToken();
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
        var start = new AppStart("android", challenge, Guid.NewGuid(), true, SharedDevice: true);
        using var response = await browser.PostAsJsonAsync(Root + "app/start", start);
        var redirect = await ReadAsync(response);
        var attempt = redirect.GetProperty("attempt").GetString()!;
        Assert.Equal($"{Origin}/app-sign-in?attempt={attempt}", redirect.GetProperty("signInUrl").GetString());
        using var bind = await browser.PostAsJsonAsync(Root + "app/bind", new { attempt });
        Assert.True((await ReadAsync(bind)).GetProperty("forceFresh").GetBoolean());
        using var duplicate = await browser.PostAsJsonAsync(Root + "app/bind", new { attempt });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        return new AppFinish(attempt, "", verifier, start.InstallationId);
    }

    private static async Task<JsonElement> CompleteAsync(HttpClient client, AppFinish finish)
    {
        using var response = await client.PostAsJsonAsync(Finish, finish);
        return await ReadAsync(response);
    }

    private static void AssertRestart(JsonElement result)
    {
        Assert.Equal("restart", result.GetProperty("outcome").GetString());
        Assert.True(!result.TryGetProperty("session", out var session) || session.ValueKind == JsonValueKind.Null);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string RandomToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
}
