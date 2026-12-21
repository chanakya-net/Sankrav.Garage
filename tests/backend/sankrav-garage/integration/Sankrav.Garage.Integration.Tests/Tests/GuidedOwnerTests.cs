using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class GuidedOwnerTests(SharedPostgresFixture postgres)
{
    private const string Email = "owner@guided.test";
    private const string Api = "/api/identity/";

    [Fact]
    public async Task OnlyProviderEvidenceCanCompleteCreationAndRetriesKeepTheWorkshop()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var weak = await factory.Accounts.SignInAsync(factory, "Owner", Email, mfa: false);
        using var first = GarageApiFactory.WithBearer(factory.CreateClient(), weak.AccessToken);
        var request = new CreateWorkshopRequest("South Motors", "+919876543210", "Road 2", RequestKey: Guid.NewGuid());
        using var refused = await first.PostAsJsonAsync("/api/workshops", new
        {
            request.Name,
            request.Phone,
            request.Address,
            request.RequestKey,
            ownerVerified = true,
        });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("second-factor-needed", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(factory.Accounts.Signals);

        var verified = await factory.Accounts.SignInAsync(factory, "Owner", Email);
        Assert.Equal(weak.User.Id, verified.User.Id);
        Assert.Empty(verified.Workshops);
        using var second = GarageApiFactory.WithBearer(factory.CreateClient(), verified.AccessToken);
        using var created = await second.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("session").GetProperty("ownerVerified").GetBoolean());

        using var retry = await second.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var replay = await GarageActors.ReadAsync<CreateWorkshopResponse>(retry);
        Assert.Equal(body.GetProperty("workshop").GetProperty("id").GetGuid(), replay.Workshop.Id);
        Assert.Single(replay.Session.Workshops);
        using var weakOwner = await factory.Accounts.CompleteAsync(factory, "Owner", Email, mfa: false);
        var outcome = await weakOwner.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("second-factor-needed", outcome.GetProperty("outcome").GetString());
        Assert.Equal(weak.User.Id, outcome.GetProperty("userId").GetGuid());
        Assert.True(!outcome.TryGetProperty("session", out var invalid) || invalid.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task WeakSessionCanUseMechanicRoleAndOnlyAFreshStrongSessionCanSwitchToOwner()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var primary = await actors.CreateOwnerWithWorkshopAsync("Owner", Email, "My workshop");
        var other = await actors.CreateOwnerWithWorkshopAsync("Boss", "boss@guided.test", "Other workshop");
        await actors.AddStaffAsync(other, "Owner", Email, WorkshopRole.Mechanic);
        var weak = await factory.Accounts.SignInAsync(factory, "Owner", Email, mfa: false);
        Assert.Null(weak.ActiveWorkshop);
        using var client = factory.CreateClient();
        using var denied = await client.PostAsJsonAsync("/api/auth/refresh",
            new RefreshRequest(weak.RefreshToken, primary.Workshop.Id));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var allowed = await client.PostAsJsonAsync("/api/auth/refresh",
            new RefreshRequest(weak.RefreshToken, other.Workshop.Id));
        var mechanic = await allowed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Mechanic", mechanic.GetProperty("activeWorkshop").GetProperty("role").GetString());
        Assert.False(mechanic.GetProperty("ownerVerified").GetBoolean());
        var strong = await factory.Accounts.SignInAsync(factory, "Owner", Email);
        using var selected = await client.PostAsJsonAsync("/api/auth/refresh",
            new RefreshRequest(strong.RefreshToken, primary.Workshop.Id));
        var result = await selected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(result.GetProperty("ownerVerified").GetBoolean());
        Assert.Equal(primary.Workshop.Id, result.GetProperty("activeWorkshop").GetProperty("workshopId").GetGuid());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GuidedBrowserAuthorizationDemandsMfaOnlyForThisAttempt(bool strong)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var accounts = factory.Accounts;
        var (tabSecret, path) = await accounts.StartAsync(browser, "Owner", Email, mfa: strong, flow: BrowserFlow.GuidedWeb);
        Assert.True(accounts.LastAuthorization?.RequireMfa);
        Assert.False(accounts.LastAuthorization?.ForceFresh);
        Assert.False(accounts.LastAuthorization?.SharedDevice);
        await SyntheticAccounts.CallbackAsync(browser, path);
        using var completion = await browser.PostAsJsonAsync(Api + "complete", new { tabSecret });
        var result = await completion.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(strong ? "signed-in" : "second-factor-needed", result.GetProperty("outcome").GetString());
        if (strong)
        {
            Assert.True(result.GetProperty("session").GetProperty("ownerVerified").GetBoolean());
        }
        else
        {
            Assert.True(!result.TryGetProperty("session", out var weak) || weak.ValueKind == JsonValueKind.Null);
        }

        using var replay = await browser.PostAsJsonAsync(Api + "complete", new { tabSecret });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        var ordinary = await accounts.SignInAsync(factory, "Staff", "other@guided.test", mfa: false);
        Assert.False(accounts.LastAuthorization?.RequireMfa);
        Assert.False(ordinary.OwnerVerified);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AppAttemptRequiresActualMfaWithoutForcingSharedOrFreshLogin(bool strong, bool forwardRequirement)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
        var installationId = Guid.NewGuid();
        using var start = await browser.PostAsJsonAsync(Api + "app/start", new
        {
            channel = "android",
            challenge,
            installationId,
            requireMfa = true,
            forceFresh = false,
        });
        var attempt = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("attempt").GetString();
        using var bind = await browser.PostAsJsonAsync(Api + "app/bind", new { attempt });
        var flags = await bind.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(flags.GetProperty("requireMfa").GetBoolean());
        Assert.False(flags.GetProperty("forceFresh").GetBoolean());
        Assert.False(flags.GetProperty("sharedDevice").GetBoolean());

        // Even an old or altered browser that drops requireMfa cannot deliver a weak session.
        var flow = forwardRequirement ? BrowserFlow.GuidedApp : BrowserFlow.App;
        var (tabSecret, path) = await factory.Accounts.StartAsync(browser, "Owner", Email, mfa: strong, flow: flow);
        Assert.Equal(forwardRequirement, factory.Accounts.LastAuthorization?.RequireMfa);
        await SyntheticAccounts.CallbackAsync(browser, path);
        using var staged = await browser.PostAsJsonAsync(Api + "complete", new { tabSecret });
        var url = (await staged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("returnUrl").GetString();
        var returnCode = new Uri(url!).Fragment[1..];
        using var completed = await browser.PostAsJsonAsync(Api + "app/complete", new { attempt, returnCode, verifier, installationId });
        var outcome = await completed.Content.ReadFromJsonAsync<JsonElement>();
        if (strong)
        {
            Assert.Equal("signed-in", outcome.GetProperty("outcome").GetString());
            Assert.True(outcome.GetProperty("session").GetProperty("ownerVerified").GetBoolean());
        }
        else
        {
            Assert.Equal("second-factor-needed", outcome.GetProperty("outcome").GetString());
            Assert.True(!outcome.TryGetProperty("session", out var session) || session.ValueKind == JsonValueKind.Null);
        }
    }
}
