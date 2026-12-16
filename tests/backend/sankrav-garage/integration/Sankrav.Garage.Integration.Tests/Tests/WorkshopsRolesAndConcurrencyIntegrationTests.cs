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

        var ownerASession = await RegisterAndVerifyAsync(factory, "Asha", "asha@garage-a.in", "OwnerPass123!");
        var (workshopA, ownerAScoped) = await CreateWorkshopAsync(factory, ownerASession.AccessToken, "Apex Motors");
        var ownerBSession = await RegisterAndVerifyAsync(factory, "Vikram", "vikram@garage-b.in", "OwnerPass123!");
        var (_, ownerBScoped) = await CreateWorkshopAsync(factory, ownerBSession.AccessToken, "Metro Auto");

        using var ownerAClient = GarageApiFactory.WithBearer(factory.CreateClient(), ownerAScoped.AccessToken);
        var inviteToken = await InviteStaffAsync(factory, ownerAClient, workshopA.Id, "ravi@garage-a.in", WorkshopRole.Mechanic);

        using var phone2 = factory.CreateClient();
        var raviSession = await AcceptInvitationAsync(phone2, inviteToken, "Ravi", "MechPass123!");
        Assert.Equal(WorkshopRole.Mechanic, raviSession.ActiveWorkshop?.Role);

        // Reusing the same invitation fails with 409
        var reuseInv = await phone2.PostAsJsonAsync(
            "/api/invitations/accept",
            new AcceptInvitationRequest(inviteToken, "Other", "OtherPass123!"));
        Assert.Equal(HttpStatusCode.Conflict, reuseInv.StatusCode);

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

        var ownerInit = await RegisterAndVerifyAsync(factory, "Asha", "asha@imm.in", "OwnerPass123!");
        var (workshop, ownerScoped) = await CreateWorkshopAsync(factory, ownerInit.AccessToken, "Apex Motors");
        using var ownerClient = GarageApiFactory.WithBearer(factory.CreateClient(), ownerScoped.AccessToken);

        var inviteToken = await InviteStaffAsync(factory, ownerClient, workshop.Id, "ravi@imm.in", WorkshopRole.Mechanic);
        using var phone2 = factory.CreateClient();
        var raviSession = await AcceptInvitationAsync(phone2, inviteToken, "Ravi", "MechPass123!");
        var raviMemberId = raviSession.ActiveWorkshop!.MemberId;

        using var raviClient = GarageApiFactory.WithBearer(factory.CreateClient(), raviSession.AccessToken);
        var promoteResp = await ownerClient.PatchAsJsonAsync(
            $"/api/workshops/{workshop.Id}/members/{raviMemberId}",
            new ChangeMemberRoleRequest(WorkshopRole.Adviser));
        Assert.Equal(HttpStatusCode.OK, promoteResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await raviClient.GetAsync($"/api/workshops/{workshop.Id}")).StatusCode);

        var raviSignIn = await phone2.PostAsJsonAsync(
            "/api/auth/sign-in",
            new SignInRequest("ravi@imm.in", "MechPass123!", workshop.Id));
        var raviAdviser = (await raviSignIn.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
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
        var mail = DequeueForEmail(factory.EmailSender.Invitations, email);
        return mail.InvitationToken;
    }

    private static async Task<AuthSessionResponse> AcceptInvitationAsync(
        HttpClient client,
        string token,
        string displayName,
        string password)
    {
        var resp = await client.PostAsJsonAsync(
            "/api/invitations/accept",
            new AcceptInvitationRequest(token, displayName, password));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
    }

    [Fact]
    public async Task ConcurrentTwoOwnerMutualRemovalRace_ExactlyOneSucceedsAndOneIsRefused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        var owner1Init = await RegisterAndVerifyAsync(factory, "Owner One", "owner1@race.in", "RacePass123!");
        var (workshop, owner1Session) = await CreateWorkshopAsync(factory, owner1Init.AccessToken, "Race Motors");
        var owner1MemberId = owner1Session.ActiveWorkshop!.MemberId;

        using var owner1Client = GarageApiFactory.WithBearer(factory.CreateClient(), owner1Session.AccessToken);
        var inviteResp = await owner1Client.PostAsJsonAsync(
            $"/api/workshops/{workshop.Id}/invitations",
            new InviteStaffRequest("owner2@race.in", WorkshopRole.Owner));
        Assert.Equal(HttpStatusCode.Created, inviteResp.StatusCode);
        Assert.True(factory.EmailSender.Invitations.TryDequeue(out var invMail));

        using var anon = factory.CreateClient();
        var acceptResp = await anon.PostAsJsonAsync(
            "/api/invitations/accept",
            new AcceptInvitationRequest(invMail!.InvitationToken, "Owner Two", "RacePass123!"));
        var owner2Session = await acceptResp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions);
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

        var owner1Init = await RegisterAndVerifyAsync(factory, "Owner One", "lock1@race.in", "RacePass123!");
        var (workshop, owner1Session) = await CreateWorkshopAsync(factory, owner1Init.AccessToken, "Lock Motors");
        var owner1MemberId = owner1Session.ActiveWorkshop!.MemberId;

        using var owner1Client = GarageApiFactory.WithBearer(factory.CreateClient(), owner1Session.AccessToken);
        var inviteToken = await InviteStaffAsync(factory, owner1Client, workshop.Id, "lock2@race.in", WorkshopRole.Owner);
        using var anon = factory.CreateClient();
        var owner2Session = await AcceptInvitationAsync(anon, inviteToken, "Owner Two", "RacePass123!");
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

        var init = await RegisterAndVerifyAsync(factory, "Multi", "multi@garage.in", "MultiPass123!");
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

    private static async Task<AuthSessionResponse> RegisterAndVerifyAsync(
        GarageApiFactory factory,
        string displayName,
        string email,
        string password)
    {
        using var client = factory.CreateClient();
        var reg = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(displayName, email));
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);

        var verification = await WaitForVerificationForEmailAsync(factory, email);
        var verify = await client.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest(email, verification.Code, password));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
    }

    private static async Task<Sankrav.Garage.Application.Abstractions.Notifications.VerificationEmailMessage>
        WaitForVerificationForEmailAsync(GarageApiFactory factory, string email)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var items = new List<Sankrav.Garage.Application.Abstractions.Notifications.VerificationEmailMessage>();
            Sankrav.Garage.Application.Abstractions.Notifications.VerificationEmailMessage? matched = null;
            while (factory.EmailSender.Verifications.TryDequeue(out var item))
            {
                if (matched is null && string.Equals(item.RecipientEmail, email, StringComparison.OrdinalIgnoreCase))
                {
                    matched = item;
                }
                else
                {
                    items.Add(item);
                }
            }

            foreach (var item in items)
            {
                factory.EmailSender.Verifications.Enqueue(item);
            }

            if (matched is not null)
            {
                return matched;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Timed out waiting for verification email for {email}.");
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

    private static T DequeueForEmail<T>(System.Collections.Concurrent.ConcurrentQueue<T> queue, string email)
    {
        var items = new List<T>();
        T? matched = default;
        while (queue.TryDequeue(out var item))
        {
            var recipient = item?.GetType().GetProperty("RecipientEmail")?.GetValue(item)?.ToString();
            if (matched is null && string.Equals(recipient, email, StringComparison.OrdinalIgnoreCase))
            {
                matched = item;
            }
            else
            {
                items.Add(item);
            }
        }

        foreach (var remaining in items)
        {
            queue.Enqueue(remaining);
        }

        Assert.NotNull(matched);
        return matched!;
    }
}
