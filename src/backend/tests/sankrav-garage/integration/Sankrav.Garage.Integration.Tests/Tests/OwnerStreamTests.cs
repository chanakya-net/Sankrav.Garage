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
using Sankrav.Identity.AspNetCore;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class OwnerStreamTests(SharedPostgresFixture postgres)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetupResolvesAnExcludedLogoutBeforeGrantingAuthority(bool currentSidRevoked)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var session = await accounts.SignInAsync(factory, "Owner", "owner@garage.test");
        await GapAsync(factory);
        accounts.Snapshot = new Snapshot([new Change(1, accounts.Subject, 1, true, 1,
            RevokedSid: currentSidRevoked ? accounts.Sid : "another-session")]);
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken);
        var request = new CreateWorkshopRequest("South Motors", "+919876543210", "Road 2", RequestKey: Guid.NewGuid());
        using var response = await client.PostAsJsonAsync("/api/workshops", request);
        Assert.Equal(currentSidRevoked ? HttpStatusCode.Unauthorized : HttpStatusCode.Created, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var stream = await context.Set<EventStream>().SingleAsync();
        Assert.False(stream.Uncertain);
        Assert.Equal(2, stream.Position);
        if (currentSidRevoked)
        {
            Assert.Empty(accounts.Signals);
        }
    }

    [Fact]
    public async Task MissingHistoryKeepsSetupPaused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var session = await factory.Accounts.SignInAsync(factory, "Owner", "owner@garage.test");
        await GapAsync(factory);
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken);
        using var response = await client.PostAsJsonAsync("/api/workshops",
            new CreateWorkshopRequest("South Motors", "+919876543210", "Road 2", RequestKey: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Empty(factory.Accounts.Signals);
    }

    [Fact]
    public async Task JoiningAfterAnExcludedSignOutChecksTheSnapshotBeforeSpendingTheInvitation()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "owner@example.test", "Garage");
        const string email = "mechanic@example.test";
        using var offer = await owner.Client.PostAsJsonAsync(
            $"/api/workshops/{owner.Workshop.Id}/invitations", new InviteStaffRequest(email, WorkshopRole.Mechanic));
        offer.EnsureSuccessStatusCode();
        var handoff = await accounts.HandoffAsync(factory, email);
        await GapAsync(factory);
        accounts.Snapshot = new Snapshot([new Change(1, accounts.Subject, 1, true, 1, RevokedSid: "previous-session")]);
        var joined = await accounts.SignInAsync(factory, "Ravi", email, handoff);
        Assert.Equal(owner.Workshop.Id, joined.ActiveWorkshop?.WorkshopId);
        Assert.Equal(WorkshopRole.Mechanic, joined.ActiveWorkshop?.Role);
    }

    private static async Task GapAsync(GarageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IIdentityInbox>();
        var item = new LifecycleEvent(Guid.NewGuid().ToString("D"), 2, 1, factory.Accounts.Subject,
            "SecurityRevisionChanged", 1, JsonSerializer.SerializeToElement(new { revision = 1 }));
        Assert.True(await inbox.CommitAsync(new Delivery("https://accounts.sankrav.test:8443", "garage", 1, 2, [item]), default));
    }
}
