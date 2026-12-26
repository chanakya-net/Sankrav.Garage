using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Sankrav.Identity.AspNetCore;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class AccountLifecycleTests(SharedPostgresFixture postgres)
{
    private const string Issuer = "https://accounts.sankrav.test:8443";
    private const string Me = "/api/auth/me";
    private const string Email = "asha@example.test";

    [Fact]
    public async Task ChangingAddressPreservesMembershipButReusingAReleasedAddressNeverInheritsIt()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", Email, "Workshop");
        var accounts = factory.Accounts;
        const string updated = "updated@example.test";
        accounts.ChangeEmail(Email, updated);
        // The old verified projection still exists in Garage when the provider reassigns the address.
        var newcomer = await accounts.SignInAsync(factory, "New person", Email);
        Assert.NotEqual(owner.Session.User.Id, newcomer.User.Id);
        Assert.Empty(newcomer.Workshops);
        Assert.Null(newcomer.ActiveWorkshop);
        var same = await accounts.SignInAsync(factory, "Asha Rao", updated);
        Assert.Equal(owner.Session.User.Id, same.User.Id);
        Assert.Equal(owner.MemberId, same.ActiveWorkshop?.MemberId);
        Assert.Equal("Asha Rao", same.User.DisplayName);
        Assert.Equal(updated, same.User.Email);
    }

    [Fact]
    public async Task UnverifiedEmailCannotStartASessionEvenWhenStatusIsActive()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        accounts.VerifiedEmail = false;
        using var refused = await accounts.CompleteAsync(factory, "Asha", Email);
        await AssertRefusalAsync(refused, "email-needed");
        Assert.Equal(0, accounts.StatusCalls);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        Assert.False(await context.StaffUsers.AnyAsync());
        accounts.VerifiedEmail = true;
        var admitted = await accounts.SignInAsync(factory, "Asha", Email);
        Assert.True(admitted.User.EmailVerified);
    }

    [Fact]
    public async Task DisableAndEnableNeverReviveOldSessionsAndClosureRetiresTheLink()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var first = await accounts.SignInAsync(factory, "Asha", Email);
        var second = await accounts.SignInAsync(factory, "Asha", Email);
        using var one = GarageApiFactory.WithBearer(factory.CreateClient(), first.AccessToken);
        using var two = GarageApiFactory.WithBearer(factory.CreateClient(), second.AccessToken);
        var subject = accounts.Subject;
        var disabled = Batch(1, subject, "AccountDisabled", new { revision = 2 });
        await DeliverAsync(factory, disabled);
        accounts.Revision = 2;
        using var denied = await accounts.CompleteAsync(factory, "Asha", Email);
        await SyntheticAccounts.AssertDeniedAsync(denied);
        Assert.Equal(HttpStatusCode.Unauthorized, (await one.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await two.GetAsync(Me)).StatusCode);
        await DeliverAsync(factory, Batch(2, subject, "AccountEnabled", new { revision = 2 }));
        await DeliverAsync(factory, disabled);
        Assert.Equal(HttpStatusCode.Unauthorized, (await one.GetAsync(Me)).StatusCode);
        var next = await accounts.SignInAsync(factory, "Asha", Email);
        Assert.Equal(first.User.Id, next.User.Id);
        await DeliverAsync(factory, Batch(3, subject, "AccountClosed", new { revision = 3 }));
        await DeliverAsync(factory, Batch(4, subject, "AccountEnabled", new { revision = 4 }));
        accounts.Revision = 4;
        using var closed = await accounts.CompleteAsync(factory, "Asha", Email);
        await SyntheticAccounts.AssertDeniedAsync(closed);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        Assert.True((await context.Set<AccountLink>().SingleAsync()).Retired);
    }

    [Fact]
    public async Task CentralEnableCannotReactivateALocallyDeactivatedPerson()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var person = await accounts.SignInAsync(factory, "Asha", Email);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var user = await context.StaffUsers.SingleAsync();
        user.Deactivate(DateTimeOffset.UtcNow);
        await context.SaveChangesAsync();
        await DeliverAsync(factory, Batch(1, accounts.Subject, "AccountEnabled", new { revision = 1 }));
        using var denied = await accounts.CompleteAsync(factory, "Asha", Email);
        await SyntheticAccounts.AssertDeniedAsync(denied);
        using var previous = GarageApiFactory.WithBearer(factory.CreateClient(), person.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await previous.GetAsync(Me)).StatusCode);
        Assert.False((await context.StaffUsers.AsNoTracking().SingleAsync()).IsActive);
    }

    [Fact]
    public async Task SecurityRevisionFloorRejectsOnlyOlderProviderProofs()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var previous = await accounts.SignInAsync(factory, "Asha", Email);
        accounts.Revision = 2;
        var current = await accounts.SignInAsync(factory, "Asha", Email);
        await DeliverAsync(factory, Batch(1, accounts.Subject, "SecurityRevisionChanged", new { revision = 2 }));
        using var oldPhone = GarageApiFactory.WithBearer(factory.CreateClient(), previous.AccessToken);
        using var newPhone = GarageApiFactory.WithBearer(factory.CreateClient(), current.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldPhone.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await newPhone.GetAsync(Me)).StatusCode);
        accounts.Revision = 1;
        using var stale = await accounts.CompleteAsync(factory, "Asha", Email);
        await SyntheticAccounts.AssertDeniedAsync(stale);
    }

    [Theory]
    [InlineData("ContactChanged")]
    [InlineData("VerificationWithdrawn")]
    public async Task ContactAndProfileEventsAdvanceMonotonicallyAndRequireUpdatedEvidence(string kind)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var initial = await accounts.SignInAsync(factory, "Asha", Email);
        await DeliverAsync(factory, Batch(1, accounts.Subject, kind, new { contactVersion = 3 }));
        await DeliverAsync(factory, Batch(2, accounts.Subject, kind, new { contactVersion = 2 }));
        await DeliverAsync(factory, Batch(3, accounts.Subject, "ProfileChanged", new { profileVersion = 8 }));
        await DeliverAsync(factory, Batch(4, accounts.Subject, "ProfileChanged", new { profileVersion = 7 }));
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var link = await context.Set<AccountLink>().AsNoTracking().SingleAsync();
        Assert.Equal(3, link.ContactVersion);
        Assert.Equal(8, link.ProfileVersion);
        Assert.False((await context.StaffUsers.AsNoTracking().SingleAsync()).EmailVerified);
        using var denied = await accounts.CompleteAsync(factory, "Asha", Email);
        await SyntheticAccounts.AssertDeniedAsync(denied);
        accounts.ContactVersion = 3;
        var updated = await accounts.SignInAsync(factory, "Asha Rao", Email);
        Assert.Equal(initial.User.Id, updated.User.Id);
        Assert.True((await context.StaffUsers.AsNoTracking().SingleAsync()).EmailVerified);
    }

    [Fact]
    public async Task SnapshotRepairsAGapWithoutDiscardingBufferedProfileOrLateReview()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var person = await accounts.SignInAsync(factory, "Asha", Email);
        using var browser = GarageApiFactory.WithBearer(factory.CreateClient(), person.AccessToken);
        await DeliverAsync(factory, Batch(2, accounts.Subject, "ProfileChanged", new { profileVersion = 7 }));
        var calls = accounts.StatusCalls;
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Me)).StatusCode);
        Assert.Equal(calls + 2, accounts.StatusCalls);

        accounts.Snapshot = new Snapshot([new Change(1, accounts.Subject, 1, true, 1)]);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountInbox>().RepairAsync(accounts, default);
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var stream = await context.Set<EventStream>().AsNoTracking().SingleAsync();
        Assert.False(stream.Uncertain);
        Assert.Equal(2, stream.Position);
        Assert.Equal(7, (await context.Set<AccountLink>().AsNoTracking().SingleAsync()).ProfileVersion);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Me)).StatusCode);
        Assert.Equal(calls + 2, accounts.StatusCalls);
        var review = Batch(1, accounts.Subject, "DeletionReviewRequested", new { caseId = "case-1" });
        await DeliverAsync(factory, review);
        await DeliverAsync(factory, review);
        Assert.Equal(1, await context.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM identity_reviews""").SingleAsync());
    }

    [Fact]
    public async Task PausingNewAdmissionsAllowsExistingAccessAndRevocations()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var person = await accounts.SignInAsync(factory, "Asha", Email);
        var sid = accounts.Sid;
        using var browser = GarageApiFactory.WithBearer(factory.CreateClient(), person.AccessToken);
        factory.Services.GetRequiredService<IdentitySettings>().AdmissionPaused = true;
        using var paused = await accounts.CompleteAsync(factory, "Asha", Email);
        await AssertRefusalAsync(paused, "unavailable");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Me)).StatusCode);
        await DeliverAsync(factory, Batch(1, accounts.Subject, "SessionRevoked", new { sid }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(Me)).StatusCode);
    }

    [Fact]
    public async Task RevocationBetweenCallbackAndCompletionFencesThePendingSession()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var accounts = factory.Accounts;
        var (tabSecret, path) = await accounts.StartAsync(browser, "Asha", Email);
        await SyntheticAccounts.CallbackAsync(browser, path);
        await DeliverAsync(factory, Batch(1, accounts.Subject, "SessionRevoked", new { sid = accounts.Sid }));
        using var completion = await browser.PostAsJsonAsync("/api/identity/complete", new { tabSecret });
        await SyntheticAccounts.AssertDeniedAsync(completion);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        Assert.False(await context.StaffUsers.AnyAsync());
    }

    [Fact]
    public async Task TwelfthSignalFailureParksTheWorkAndKeepsWorkshopCreationBlocked()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var person = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        using var browser = GarageApiFactory.WithBearer(factory.CreateClient(), person.AccessToken);
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = "UPDATE identity_signals SET attempts=11,background_attempts=11";
        Assert.Equal(1, await query.ExecuteNonQueryAsync());
        factory.Accounts.Unavailable = true;
        var request = new WorkshopProfileRequest("Motors", "+919876543210", "Road 1");
        using var refused = await browser.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountMaintenance>().RunAsync(default);
        query.CommandText = "SELECT failed AND background_attempts=12 AND due IS NULL FROM identity_signals";
        Assert.True(Assert.IsType<bool>(await query.ExecuteScalarAsync()));
        factory.Accounts.Unavailable = false;
        using var blocked = await browser.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        Assert.Equal(2, factory.Accounts.Signals.Count);
    }

    [Fact]
    public async Task SignalOutagePreservesTheSignalIdentifierAndCommitsNoWorkshopUntilAcknowledged()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var accounts = factory.Accounts;
        var person = await accounts.SignInAsync(factory, "Asha", Email);
        using var browser = GarageApiFactory.WithBearer(factory.CreateClient(), person.AccessToken);
        var request = new WorkshopProfileRequest("Motors", "+919876543210", "Road 1");
        accounts.Unavailable = true;
        using var refused = await browser.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        var first = Assert.Single(accounts.Signals);
        Assert.Equal("LinkEstablished", first.Type);
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT NOT EXISTS(SELECT FROM workshops) AND NOT EXISTS(SELECT FROM workshop_members)
                AND NOT EXISTS(SELECT FROM identity_links WHERE protection_acknowledged_at IS NOT NULL)
            """;
        Assert.True(Assert.IsType<bool>(await query.ExecuteScalarAsync()));
        accounts.Unavailable = false;
        clock.Advance(TimeSpan.FromSeconds(30));
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountMaintenance>().RunAsync(default);
        Assert.Equal(first, accounts.Signals.Last());
        using var retry = await browser.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal("ProtectedBusinessHistoryEstablished", accounts.Signals.Last().Type);
        query.CommandText = "SELECT protection_acknowledged_at IS NOT NULL AND link_acknowledged_at IS NOT NULL FROM identity_links";
        Assert.True(Assert.IsType<bool>(await query.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task FailedEventTransactionIsNotAcknowledgedAndCanBeRetried()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var person = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        var delivery = Batch(1, factory.Accounts.Subject, "AccountDisabled", new { revision = 2 });
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = "REVOKE UPDATE ON identity_event_inbox FROM garage_app";
        await query.ExecuteNonQueryAsync();
        var failure = await Assert.ThrowsAsync<PostgresException>(() => DeliverAsync(factory, delivery));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, failure.SqlState);
        query.CommandText = """
            SELECT NOT EXISTS(SELECT FROM identity_event_inbox) AND NOT EXISTS(SELECT FROM staff_users WHERE centrally_blocked)
            """;
        Assert.True(Assert.IsType<bool>(await query.ExecuteScalarAsync()));
        query.CommandText = "GRANT UPDATE ON identity_event_inbox TO garage_app";
        await query.ExecuteNonQueryAsync();
        using var prior = GarageApiFactory.WithBearer(factory.CreateClient(), person.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await prior.GetAsync(Me)).StatusCode);
        await DeliverAsync(factory, delivery);
        Assert.Equal(HttpStatusCode.Unauthorized, (await prior.GetAsync(Me)).StatusCode);
    }

    [Fact]
    public async Task OwnerInvitationRequiresStrongAuthenticationAndRepeatedHandoffsReuseOneMembershipAndAudit()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "owner@garage.in", "Workshop");
        var accounts = factory.Accounts;
        using var offer = await owner.Client.PostAsJsonAsync(
            $"/api/workshops/{owner.Workshop.Id}/invitations", new InviteStaffRequest(Email, WorkshopRole.Owner));
        Assert.Equal(HttpStatusCode.Created, offer.StatusCode);
        var handoff = await accounts.HandoffAsync(factory, Email);
        using var weak = await accounts.CompleteAsync(factory, "Asha", Email, handoff, mfa: false);
        await AssertRefusalAsync(weak, "second-factor-needed");
        var accepted = await accounts.SignInAsync(factory, "Asha", Email, await accounts.HandoffAsync(factory, Email));
        Assert.Equal(WorkshopRole.Owner, accepted.ActiveWorkshop?.Role);
        var repeated = await accounts.SignInAsync(factory, "Asha", Email, await accounts.HandoffAsync(factory, Email));
        Assert.Equal(accepted.ActiveWorkshop?.MemberId, repeated.ActiveWorkshop?.MemberId);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var count = await context.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM identity_join_audit""").SingleAsync();
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task WithdrawingAnOfferPreventsAStillValidProviderHandoffFromJoining()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "owner@garage.in", "Workshop");
        var invites = $"/api/workshops/{owner.Workshop.Id}/invitations";
        using var offer = await owner.Client.PostAsJsonAsync(invites, new InviteStaffRequest(Email, WorkshopRole.Adviser));
        Assert.Equal(HttpStatusCode.Created, offer.StatusCode);
        var id = (await offer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var handoff = await factory.Accounts.HandoffAsync(factory, Email);
        using var withdrawn = await owner.Client.DeleteAsync($"{invites}/{id}");
        withdrawn.EnsureSuccessStatusCode();
        using var attempt = await factory.Accounts.CompleteAsync(factory, "Asha", Email, handoff);
        await SyntheticAccounts.AssertDeniedAsync(attempt);
        var session = await factory.Accounts.SignInAsync(factory, "Asha", Email);
        Assert.Empty(session.Workshops);
    }

    private static Delivery Batch(long position, string subject, string type, object payload) =>
        new(Issuer, "garage", 1, 2,
            [new LifecycleEvent(Guid.NewGuid().ToString("D"), position, 1, subject, type, 1, JsonSerializer.SerializeToElement(payload))]);

    private static async Task DeliverAsync(GarageApiFactory factory, Delivery batch)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IIdentityInbox>().CommitAsync(batch, default));
    }

    private static async Task AssertRefusalAsync(HttpResponseMessage response, string expected)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected, result.GetProperty("outcome").GetString());
        Assert.True(!result.TryGetProperty("session", out var session) || session.ValueKind == JsonValueKind.Null);
    }
}
