using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Sankrav.Identity.AspNetCore;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class IdentitySessionTests(SharedPostgresFixture postgres)
{
    private const string Issuer = "https://accounts.sankrav.test:8443";
    private const string Me = "/api/auth/me";
    private const string Refresh = "/api/auth/refresh";
    private const string Email = "asha@example.test";

    [Fact]
    public async Task OwnerGateSurvivesRotationAndOutageDoesNotSpendRefresh()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var weak = await factory.Accounts.SignInAsync(factory, "Asha", Email, mfa: false);
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), weak.AccessToken);
        var request = new WorkshopProfileRequest("Asha Motors", "+919876543210", "12 Main Road");
        using var denied = await client.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("second-factor-needed", await denied.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", Email, "Asha Motors");
        using var weakOwner = await factory.Accounts.CompleteAsync(factory, "Asha", Email, mfa: false);
        Assert.Equal("second-factor-needed", (await weakOwner.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString());
        using var anonymous = factory.CreateClient();
        var switchWorkshop = new RefreshRequest(weak.RefreshToken, owner.Workshop.Id);
        using var refused = await anonymous.PostAsJsonAsync(Refresh, switchWorkshop);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        using var retained = await anonymous.PostAsJsonAsync(Refresh, new RefreshRequest(weak.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);

        var calls = factory.Accounts.StatusCalls;
        factory.Accounts.Unavailable = true;
        clock.Advance(TimeSpan.FromSeconds(298));
        using var fresh = await owner.Client.GetAsync(Me);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal(calls, factory.Accounts.StatusCalls);
        clock.Advance(TimeSpan.FromSeconds(3));
        using var paused = await owner.Client.GetAsync(Me);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, paused.StatusCode);
        Assert.NotNull(paused.Headers.RetryAfter);
        var refresh = new RefreshRequest(owner.Session.RefreshToken);
        using var unavailable = await anonymous.PostAsJsonAsync(Refresh, refresh);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        factory.Accounts.Unavailable = false;
        var token = owner.Session;
        for (var index = 0; index < 50; index++)
        {
            clock.Advance(TimeSpan.FromHours(2));
            using var response = await anonymous.PostAsJsonAsync(Refresh, new RefreshRequest(token.RefreshToken));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            token = await GarageActors.ReadAsync<AuthSessionResponse>(response);
            Assert.Equal(owner.Session.FamilyId, token.FamilyId);
            Assert.Equal(owner.Workshop.Id, token.ActiveWorkshop!.WorkshopId);
        }
    }

    [Fact]
    public async Task AgedRequestsCoalesceAndInactiveRevokes()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var actor = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", Email, "Motors");
        var count = factory.Accounts.StatusCalls;
        clock.Advance(TimeSpan.FromSeconds(301));
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => actor.Client.GetStringAsync(Me)));
        Assert.Equal(count + 1, factory.Accounts.StatusCalls);
        clock.Advance(TimeSpan.FromSeconds(301));
        factory.Accounts.Active = false;
        using var rejected = await actor.Client.GetAsync(Me);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        factory.Accounts.Active = true;
        using var revoked = await actor.Client.GetAsync(Me);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task LogoutRevokesAllSiblingSessionsButNotAnotherDevice()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var session = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        using var first = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken);
        using var create = await first.PostAsJsonAsync("/api/workshops", new WorkshopProfileRequest("Motors", "+919876543210", "Road 1"));
        create.EnsureSuccessStatusCode();
        var sibling = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("session");
        using var other = GarageApiFactory.WithBearer(factory.CreateClient(), sibling.GetProperty("accessToken").GetString()!);
        var second = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        using var phone = GarageApiFactory.WithBearer(factory.CreateClient(), second.AccessToken);
        using var offline = factory.CreateClient();
        using var result = await offline.PostAsJsonAsync("/api/auth/sign-out", new { session.SignOutToken });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("pending", (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("centralSignOut").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync(Me)).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        await scope.ServiceProvider.GetRequiredService<AccountMaintenance>().RunAsync(CancellationToken.None);
        Assert.Equal(1, await context.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM identity_terminations WHERE due IS NULL
            """).SingleAsync());
    }

    [Fact]
    public async Task GapAppliesRevocationImmediatelyThenDrainsAndConflictingReplayQuarantines()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var session = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken);
        var accounts = factory.Accounts;
        await using var scope = factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IIdentityInbox>();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var second = Event(2, accounts.Subject, "SessionRevoked", new { sid = accounts.Sid });
        var first = Event(1, accounts.Subject, "ProfileChanged", new { profileVersion = 2 });
        Assert.True(await inbox.CommitAsync(Batch(second), default));
        Assert.True(await context.Set<EventStream>().AsNoTracking().AllAsync(s => s.Uncertain && s.Position == 0));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Me)).StatusCode);
        Assert.True(await inbox.CommitAsync(Batch(first), default));
        Assert.True(await inbox.CommitAsync(Batch(first, second), default));
        var stream = await context.Set<EventStream>().AsNoTracking().SingleAsync();
        Assert.False(stream.Uncertain);
        Assert.Equal(2, stream.Position);
        Assert.False(await inbox.CommitAsync(Batch(first with { Id = Guid.NewGuid().ToString("D") }), default));
        Assert.True((await context.Set<EventStream>().AsNoTracking().SingleAsync()).Quarantined);
        Assert.Empty(await context.Database.SqlQuery<string>($"SELECT sid AS \"Value\" FROM identity_terminations").ToListAsync());
    }

    [Fact]
    public async Task BackChannelLogoutTargetsOnlySpecifiedSessionAndDeduplicates()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var account = factory.Accounts;
        var first = await account.SignInAsync(factory, "Asha", Email);
        var sid = account.Sid;
        var second = await account.SignInAsync(factory, "Asha", Email);
        await using var scope = factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IIdentityInbox>();
        var notice = new Logout(Issuer, "garage-web-local", 1, 2, "notice", [], Sid: sid);
        Assert.True(await inbox.LogoutAsync(notice, default));
        Assert.True(await inbox.LogoutAsync(notice, default));
        using var one = GarageApiFactory.WithBearer(factory.CreateClient(), first.AccessToken);
        using var two = GarageApiFactory.WithBearer(factory.CreateClient(), second.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await one.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await two.GetAsync(Me)).StatusCode);
    }

    private static LifecycleEvent Event(long position, string sub, string kind, object payload) =>
        new(Guid.NewGuid().ToString("D"), position, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            sub, kind, 1, JsonSerializer.SerializeToElement(payload));

    private static Delivery Batch(params LifecycleEvent[] events) => new(Issuer, "garage", 1, 2, events);
}
