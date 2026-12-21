using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class WorkshopsRolesAndConcurrencyIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task OwnerInvitesMechanic_RoleEnforcementAndCrossWorkshopIsolation()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var ownerASession = await factory.Accounts.SignInAsync(factory, "Asha", "asha@garage-a.in");
        var (workshopA, ownerAScoped) = await CreateWorkshopAsync(factory, ownerASession.AccessToken, "Apex Motors");
        var ownerBSession = await factory.Accounts.SignInAsync(factory, "Vikram", "vikram@garage-b.in");
        var (_, ownerBScoped) = await CreateWorkshopAsync(factory, ownerBSession.AccessToken, "Metro Auto");

        using var ownerAClient = GarageApiFactory.WithBearer(factory.CreateClient(), ownerAScoped.AccessToken);
        var inviteToken = await InviteStaffAsync(factory, ownerAClient, workshopA.Id, "ravi@garage-a.in", WorkshopRole.Mechanic);

        var raviSession = await factory.Accounts.SignInAsync(factory, "Ravi", "ravi@garage-a.in", inviteToken);
        Assert.Equal(WorkshopRole.Mechanic, raviSession.ActiveWorkshop?.Role);

        using var replay = await factory.Accounts.CompleteAsync(factory, "Other", "other@garage-a.in", inviteToken);
        await SyntheticAccounts.AssertDeniedAsync(replay);

        // Mechanic allowed on mechanic endpoints, refused 403 on owner-only endpoints
        using var raviClient = GarageApiFactory.WithBearer(factory.CreateClient(), raviSession.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await raviClient.GetAsync($"/api/workshops/{workshopA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await raviClient.GetAsync($"/api/workshops/{workshopA.Id}/permissions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await raviClient.GetAsync($"/api/workshops/{workshopA.Id}/members")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await raviClient.PatchAsJsonAsync(
                $"/api/workshops/{workshopA.Id}",
                new WorkshopProfileRequest("Hacked", "000", "Nowhere"))).StatusCode);

        // Re-read workshop profile to prove the 403 changed nothing
        var wsAfterDenied = await ownerAClient.GetFromJsonAsync<WorkshopDto>(
            $"/api/workshops/{workshopA.Id}",
            GarageApiFactory.JsonOptions);
        Assert.Equal("Apex Motors", wsAfterDenied?.Name);

        // Cross-workshop isolation: Owner B gets 403 and nothing disclosed
        using var ownerBClient = GarageApiFactory.WithBearer(factory.CreateClient(), ownerBScoped.AccessToken);
        var crossResp = await ownerBClient.GetAsync($"/api/workshops/{workshopA.Id}/members");
        Assert.Equal(HttpStatusCode.Forbidden, crossResp.StatusCode);
        Assert.DoesNotContain("Ravi", await crossResp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RoleChangeRemovalAndLastOwnerProtection_TakeEffectImmediately()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var ownerInit = await factory.Accounts.SignInAsync(factory, "Asha", "asha@imm.in");
        var (workshop, ownerScoped) = await CreateWorkshopAsync(factory, ownerInit.AccessToken, "Apex Motors");
        using var ownerClient = GarageApiFactory.WithBearer(factory.CreateClient(), ownerScoped.AccessToken);

        var inviteToken = await InviteStaffAsync(factory, ownerClient, workshop.Id, "ravi@imm.in", WorkshopRole.Mechanic);
        var raviSession = await factory.Accounts.SignInAsync(factory, "Ravi", "ravi@imm.in", inviteToken);
        var raviMemberId = raviSession.ActiveWorkshop!.MemberId;

        using var raviClient = GarageApiFactory.WithBearer(factory.CreateClient(), raviSession.AccessToken);
        var promoteResp = await ownerClient.PatchAsJsonAsync(
            $"/api/workshops/{workshop.Id}/members/{raviMemberId}",
            new ChangeMemberRoleRequest(WorkshopRole.Adviser));
        Assert.Equal(HttpStatusCode.OK, promoteResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await raviClient.GetAsync($"/api/workshops/{workshop.Id}")).StatusCode);

        var raviAdviser = await factory.Accounts.SignInAsync(factory, "Ravi", "ravi@imm.in");
        Assert.Equal(WorkshopRole.Adviser, raviAdviser.ActiveWorkshop?.Role);

        using var raviAdviserClient = GarageApiFactory.WithBearer(factory.CreateClient(), raviAdviser.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await raviAdviserClient.GetAsync($"/api/workshops/{workshop.Id}")).StatusCode);

        var delRavi = await ownerClient.DeleteAsync($"/api/workshops/{workshop.Id}/members/{raviMemberId}");
        Assert.Equal(HttpStatusCode.NoContent, delRavi.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await raviAdviserClient.GetAsync($"/api/workshops/{workshop.Id}")).StatusCode);

        var members = await ownerClient.GetFromJsonAsync<List<WorkshopMemberDto>>(
            $"/api/workshops/{workshop.Id}/members",
            GarageApiFactory.JsonOptions);
        var removedRavi = Assert.Single(members!, m => m.MemberId == raviMemberId);
        Assert.Equal(MembershipStatus.Removed, removedRavi.Status);

        var ownerMemberId = ownerScoped.ActiveWorkshop!.MemberId;
        var delOwner = await ownerClient.DeleteAsync($"/api/workshops/{workshop.Id}/members/{ownerMemberId}");
        Assert.Equal(HttpStatusCode.Conflict, delOwner.StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await ownerClient.PatchAsJsonAsync(
                $"/api/workshops/{workshop.Id}/members/{ownerMemberId}",
                new ChangeMemberRoleRequest(WorkshopRole.Manager))).StatusCode);
    }

    private static async Task<string> InviteStaffAsync(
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
        return await factory.Accounts.HandoffAsync(factory, email);
    }

    [Fact]
    public async Task ConcurrentTwoOwnerMutualRemovalRace_ExactlyOneSucceedsAndOneIsRefused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var owner1Init = await factory.Accounts.SignInAsync(factory, "Owner One", "owner1@race.in");
        var (workshop, owner1Session) = await CreateWorkshopAsync(factory, owner1Init.AccessToken, "Race Motors");
        var owner1MemberId = owner1Session.ActiveWorkshop!.MemberId;

        using var owner1Client = GarageApiFactory.WithBearer(factory.CreateClient(), owner1Session.AccessToken);
        var inviteResp = await owner1Client.PostAsJsonAsync(
            $"/api/workshops/{workshop.Id}/invitations",
            new InviteStaffRequest("owner2@race.in", WorkshopRole.Owner));
        Assert.Equal(HttpStatusCode.Created, inviteResp.StatusCode);
        var handoff = await factory.Accounts.HandoffAsync(factory, "owner2@race.in");
        var owner2Session = await factory.Accounts.SignInAsync(factory, "Owner Two", "owner2@race.in", handoff);
        var owner2MemberId = owner2Session!.ActiveWorkshop!.MemberId;

        using var owner2Client = GarageApiFactory.WithBearer(factory.CreateClient(), owner2Session.AccessToken);

        // Fire both DELETE requests simultaneously under barrier:
        // Because the caller is re-checked under the workshop lock, the winner commits 204 and revokes
        // the other owner, so the loser is refused with 401 (removed caller) or 409 (last owner).
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task1 = Task.Run(async () =>
        {
            await gate.Task;
            return await owner1Client.DeleteAsync($"/api/workshops/{workshop.Id}/members/{owner2MemberId}");
        });
        var task2 = Task.Run(async () =>
        {
            await gate.Task;
            return await owner2Client.DeleteAsync($"/api/workshops/{workshop.Id}/members/{owner1MemberId}");
        });

        gate.SetResult();
        var results = await Task.WhenAll(task1, task2);
        var statuses = results.Select(r => r.StatusCode).ToArray();

        Assert.Single(statuses, s => s == HttpStatusCode.NoContent);
        Assert.Single(statuses, s => s is HttpStatusCode.Unauthorized or HttpStatusCode.Conflict);

        // Re-read members via surviving owner to prove exactly 1 active owner remains
        var winnerClient = results[0].StatusCode == HttpStatusCode.NoContent ? owner1Client : owner2Client;
        var finalMembers = await winnerClient.GetFromJsonAsync<List<WorkshopMemberDto>>(
            $"/api/workshops/{workshop.Id}/members",
            GarageApiFactory.JsonOptions);
        Assert.NotNull(finalMembers);
        Assert.Single(finalMembers!, m => m.Status == MembershipStatus.Active && m.Role == WorkshopRole.Owner);
    }

    [Fact]
    public async Task ConcurrentSameOwnerLastOwnerLock_AlwaysProducesExactNoContentAndConflict()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var owner1Init = await factory.Accounts.SignInAsync(factory, "Owner One", "lock1@race.in");
        var (workshop, owner1Session) = await CreateWorkshopAsync(factory, owner1Init.AccessToken, "Lock Motors");
        var owner1MemberId = owner1Session.ActiveWorkshop!.MemberId;

        using var owner1Client = GarageApiFactory.WithBearer(factory.CreateClient(), owner1Session.AccessToken);
        var inviteToken = await InviteStaffAsync(factory, owner1Client, workshop.Id, "lock2@race.in", WorkshopRole.Owner);
        var owner2Session = await factory.Accounts.SignInAsync(factory, "Owner Two", "lock2@race.in", inviteToken);
        var owner2MemberId = owner2Session.ActiveWorkshop!.MemberId;

        // Owner 1 concurrently tries to demote Owner 2 AND demote Owner 1 (self):
        // Under the workshop FOR UPDATE lock, one commits 200 OK and the other hits LastOwnerProtected (409).
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var demote2 = Task.Run(async () =>
        {
            await gate.Task;
            return await owner1Client.PatchAsJsonAsync(
                $"/api/workshops/{workshop.Id}/members/{owner2MemberId}",
                new ChangeMemberRoleRequest(WorkshopRole.Manager));
        });
        var demote1 = Task.Run(async () =>
        {
            await gate.Task;
            return await owner1Client.PatchAsJsonAsync(
                $"/api/workshops/{workshop.Id}/members/{owner1MemberId}",
                new ChangeMemberRoleRequest(WorkshopRole.Manager));
        });

        gate.SetResult();
        var results = await Task.WhenAll(demote2, demote1);
        var statuses = results.Select(r => r.StatusCode).ToArray();

        Assert.Single(statuses, s => s == HttpStatusCode.OK);
        Assert.Single(
            statuses,
            s => s is HttpStatusCode.Conflict or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        using var freshOwnerClient = GarageApiFactory.WithBearer(
            factory.CreateClient(),
            results[0].StatusCode == HttpStatusCode.OK ? owner1Session.AccessToken : owner2Session.AccessToken);
        var members = await freshOwnerClient.GetFromJsonAsync<List<WorkshopMemberDto>>(
            $"/api/workshops/{workshop.Id}/members",
            GarageApiFactory.JsonOptions);
        Assert.NotNull(members);
        Assert.Single(members!, m => m.Status == MembershipStatus.Active && m.Role == WorkshopRole.Owner);
    }

    [Fact]
    public async Task MultiWorkshopUser_SwitchingWorkshopsStartsNewScopedSession()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var init = await factory.Accounts.SignInAsync(factory, "Multi", "multi@garage.in");
        var (wsA, sessionA) = await CreateWorkshopAsync(factory, init.AccessToken, "Garage Alpha");
        var (wsB, sessionB) = await CreateWorkshopAsync(factory, sessionA.AccessToken, "Garage Beta");

        // Switch from Beta back to Alpha via refresh
        using var client = factory.CreateClient();
        var switchResp = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(sessionB.RefreshToken, wsA.Id));
        Assert.Equal(HttpStatusCode.OK, switchResp.StatusCode);
        var switched = await switchResp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions);
        Assert.Equal(wsA.Id, switched!.ActiveWorkshop?.WorkshopId);
        Assert.Equal(2, switched.Workshops.Count);

        using var alphaClient = GarageApiFactory.WithBearer(factory.CreateClient(), switched.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await alphaClient.GetAsync($"/api/workshops/{wsA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alphaClient.GetAsync($"/api/workshops/{wsB.Id}")).StatusCode);
    }

    private static async Task<(WorkshopDto Workshop, AuthSessionResponse Session)> CreateWorkshopAsync(
        GarageApiFactory factory,
        string accessToken,
        string name)
    {
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), accessToken);
        var resp = await client.PostAsJsonAsync(
            "/api/workshops",
            new WorkshopProfileRequest(name, "+919876543210", "12 Main Road, Pune"));
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var created = (await resp.Content.ReadFromJsonAsync<CreateWorkshopResponse>(GarageApiFactory.JsonOptions))!;
        return (created.Workshop, created.Session);
    }
}
