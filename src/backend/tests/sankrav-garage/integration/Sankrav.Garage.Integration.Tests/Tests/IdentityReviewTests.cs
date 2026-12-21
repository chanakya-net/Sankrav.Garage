using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class IdentityReviewTests(SharedPostgresFixture postgres)
{
    private const string Issuer = "https://accounts.sankrav.test:8443";
    private const string Email = "asha@example.test";

    [Fact]
    public async Task SharedJoinAcceptsOnlyTheVerifiedOfferWithoutIssuingCredentialsForThePriorSid()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "owner@example.test", "Motors");
        var accounts = factory.Accounts;
        using var offer = await owner.Client.PostAsJsonAsync(
            $"/api/workshops/{owner.Workshop.Id}/invitations", new InviteStaffRequest(Email, WorkshopRole.Mechanic));
        offer.EnsureSuccessStatusCode();
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        browser.DefaultRequestHeaders.Add("X-Garage-Shared-Device", "true");
        var handoff = await accounts.HandoffAsync(factory, Email);
        var (tabSecret, path) = await accounts.StartAsync(browser, "Asha", Email, handoff);
        browser.DefaultRequestHeaders.Remove("X-Garage-Shared-Device");
        await SyntheticAccounts.CallbackAsync(browser, path);
        using var completion = await browser.PostAsJsonAsync("/api/identity/complete", new { tabSecret });
        var result = await completion.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("joined", result.GetProperty("outcome").GetString());
        Assert.Equal(owner.Workshop.Id, result.GetProperty("workshopId").GetGuid());
        Assert.True(!result.TryGetProperty("session", out var session) || session.ValueKind == JsonValueKind.Null);
        var sid = accounts.Sid;
        var fresh = await accounts.SignInAsync(factory, "Asha", Email);
        Assert.NotEqual(sid, accounts.Sid);
        Assert.Equal(result.GetProperty("userId").GetGuid(), fresh.User.Id);
        Assert.Equal(WorkshopRole.Mechanic, fresh.ActiveWorkshop!.Role);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        Assert.True(await context.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM identity_terminations WHERE sid={sid} AND finished_at IS NOT NULL) AS "Value"
            """).SingleAsync());
    }

    [Fact]
    public async Task SerializerDriftAcceptsTheSameFactsButNotADifferentPayload()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var inbox = scope.ServiceProvider.GetRequiredService<AccountInbox>();
        var item = new LifecycleEvent(Guid.NewGuid().ToString("D"), 1, 10, "staff", "ProfileChanged", 1,
            JsonSerializer.SerializeToElement(new { profileVersion = 1 }));
        var batch = new Delivery(Issuer, "garage", 10, 20, [item]);
        Assert.True(await inbox.CommitAsync(batch, default));
        await context.Database.ExecuteSqlAsync($"""
            UPDATE identity_event_inbox SET digest='previous-format',payload=payload::jsonb::text WHERE event_id={item.Id}
            """);
        Assert.True(await inbox.CommitAsync(batch, default));
        var changed = item with { Payload = JsonSerializer.SerializeToElement(new { profileVersion = 2 }) };
        Assert.False(await inbox.CommitAsync(batch with { Events = [changed] }, default));
        Assert.True((await context.Set<EventStream>().AsNoTracking().SingleAsync()).Quarantined);
    }

    [Fact]
    public async Task UnrecoverableSnapshotGapQuarantinesAndRevokes()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var account = factory.Accounts;
        var person = await account.SignInAsync(factory, "Asha", Email);
        await using var scope = factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<AccountInbox>();
        var item = new LifecycleEvent(Guid.NewGuid().ToString("D"), 2, 10, "other", "ProfileChanged", 1,
            JsonSerializer.SerializeToElement(new { profileVersion = 1 }));
        Assert.True(await inbox.CommitAsync(new Delivery(Issuer, "garage", 10, 20, [item]), default));
        await inbox.RepairAsync(account, default);
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        Assert.True((await context.Set<EventStream>().AsNoTracking().SingleAsync()).Quarantined);
        using var browser = GarageApiFactory.WithBearer(factory.CreateClient(), person.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);
        using var attempt = await account.CompleteAsync(factory, "Asha", Email);
        Assert.Equal("unavailable", (await attempt.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString());
        Assert.NotNull(attempt.Headers.RetryAfter);
        await AssertRevokedAsync(context, person.User.Id);
    }

    private static async Task AssertRevokedAsync(GarageDbContext context, Guid userId)
    {
        await using var tx = await context.Database.BeginTransactionAsync();
        await context.SetLocalConfigAsync(PostgresSessionSettings.StaffUserIdSetting, userId.ToString("D"), default);
        Assert.NotNull((await context.StaffSessions.SingleAsync()).RevokedAt);
    }

    [Fact]
    public async Task FailedFirstTerminationLeavesOneDurableRetryAndSignOutRemainsLocal()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var session = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken);
        factory.Accounts.Unavailable = true;
        using var response = await client.PostAsJsonAsync("/api/auth/sign-out", new { session.SignOutToken });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        Assert.True(await context.Database.SqlQuery<bool>($"""
            SELECT attempts=1 AND due IS NOT NULL AND finished_at IS NULL AS "Value" FROM identity_terminations
            """).SingleAsync());
        factory.Accounts.Unavailable = false;
        clock.Advance(TimeSpan.FromSeconds(30));
        await scope.ServiceProvider.GetRequiredService<AccountMaintenance>().RunAsync(default);
        Assert.True(await context.Database.SqlQuery<bool>($"""
            SELECT attempts=2 AND due IS NULL AND finished_at IS NOT NULL AS "Value" FROM identity_terminations
            """).SingleAsync());
    }

    [Fact]
    public async Task SignOutRetryCannotAffectAFreshSignIn()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var old = await accounts.SignInAsync(factory, "Asha", Email);
        var fresh = await accounts.SignInAsync(factory, "Asha", Email);
        using var browser = GarageApiFactory.WithBearer(factory.CreateClient(), fresh.AccessToken);
        using var invalid = await browser.PostAsJsonAsync("/api/auth/sign-out", new { signOutToken = "malformed" });
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        for (var i = 0; i < 2; i++)
        {
            using var result = await browser.PostAsJsonAsync("/api/auth/sign-out", new { old.SignOutToken });
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/auth/me")).StatusCode);
        }
    }
}
