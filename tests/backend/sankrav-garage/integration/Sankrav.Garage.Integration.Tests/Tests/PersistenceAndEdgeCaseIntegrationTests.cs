using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.RateLimiting;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class PersistenceAndEdgeCaseIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task LockBudgetsAndRowLocks_WorkAgainstRealPostgres()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var dataSource = new NpgsqlDataSourceBuilder(db.RuntimeConnectionString).Build();
        var lockTimeouts = new DatabaseLockTimeouts(Options.Create(new DatabaseLockOptions()));

        var dbOptions = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(dataSource)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(RowLockCommandInterceptor.Instance)
            .Options;

        await using var context = new GarageDbContext(dbOptions);
        await using var tx = await context.Database.BeginTransactionAsync();

        var initial = await DatabaseLockTimeouts.ReadLockTimeoutAsync(context, CancellationToken.None);
        await using (await lockTimeouts.EnterLockBudgetAsync(context, LockWait.Brief, CancellationToken.None))
        {
            var inside = await DatabaseLockTimeouts.ReadLockTimeoutAsync(context, CancellationToken.None);
            Assert.Equal("3s", inside);
        }

        var restored = await DatabaseLockTimeouts.ReadLockTimeoutAsync(context, CancellationToken.None);
        Assert.Equal(initial, restored);

        _ = await context.StaffUsers.ForNoKeyUpdate().LockListAsync(context, CancellationToken.None);
        _ = await context.StaffUsers.ForShare().LockListAsync(context, CancellationToken.None);
        _ = await context.StaffUsers.ForUpdateSkipLocked().LockListAsync(context, CancellationToken.None);
        await tx.CommitAsync();
    }

    [Fact]
    public async Task RowLockReload_And_TransactionRequiredSessionSettings_WorkAgainstRealPostgres()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var dataSource = new NpgsqlDataSourceBuilder(db.RuntimeConnectionString).Build();
        var dbOptions = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(dataSource)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(RowLockCommandInterceptor.Instance)
            .Options;

        await using var context = new GarageDbContext(dbOptions);
        await using (var tx = await context.Database.BeginTransactionAsync())
        {
            var seeded = Domain.Entities.StaffUser.CreateWithEmail("Reload", "reload@g.in", "h", true, DateTimeOffset.UtcNow);
            context.StaffUsers.Add(seeded);
            await context.SaveChangesAsync();

            var locked = await context.StaffUsers
                .Where(u => u.Id == seeded.Id)
                .ForUpdate()
                .LockSingleOrDefaultAsync(context, CancellationToken.None);
            Assert.NotNull(locked);

            var lockedList = await context.StaffUsers
                .Where(u => u.Id == seeded.Id)
                .ForUpdate()
                .LockListAsync(context, CancellationToken.None);
            Assert.Single(lockedList);
            await tx.CommitAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, string.Empty, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.SetLocalConfigsAsync([], CancellationToken.None));
    }

    [Fact]
    public async Task RateLimitStore_BackoffFastPathAndCleanup_WorkAgainstRealPostgres()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var dataSource = new NpgsqlDataSourceBuilder(db.RuntimeConnectionString).Build();
        var lockTimeouts = new DatabaseLockTimeouts(Options.Create(new DatabaseLockOptions()));
        var store = new PostgresRateLimitStore(dataSource, lockTimeouts, NullLogger<PostgresRateLimitStore>.Instance);

        var t0 = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        var budget = new RateBudget("test.policy", "bucket-1", Limit: 1, WindowSeconds: 10, BackoffSeconds: 30);

        Assert.True((await store.AcquireAsync([budget], t0, CancellationToken.None)).Allowed);
        var blocked = await store.AcquireAsync([budget], t0.AddSeconds(1), CancellationToken.None);
        Assert.False(blocked.Allowed);
        Assert.True(blocked.RetryAfterSeconds >= 29);

        var fastBlocked = await store.AcquireAsync([budget], t0.AddSeconds(2), CancellationToken.None);
        Assert.False(fastBlocked.Allowed);

        var deleted = await store.DeleteExpiredAsync(t0.AddMinutes(5), 50, CancellationToken.None);
        Assert.Equal(1, deleted);
    }

    [Fact]
    public async Task WorkshopUpdateInvitationsListAndErrorPaths_WorkEndToEnd()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);

        using var anon = factory.CreateClient();
        await anon.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Asha", "edge@garage.in"));
        var ver = await factory.EmailSender.WaitForVerificationAsync();

        // Wrong verification code increments attempts and returns 400
        var badVerify = await anon.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest("edge@garage.in", "000000", "EdgePass123!"));
        Assert.Equal(HttpStatusCode.BadRequest, badVerify.StatusCode);

        // Correct verification succeeds
        var okVerify = await anon.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest("edge@garage.in", ver.Code, "EdgePass123!"));
        var session = (await okVerify.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;

        using var ownerClient = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken);
        var wsResp = await ownerClient.PostAsJsonAsync(
            "/api/workshops",
            new WorkshopProfileRequest("Edge Motors", "+919876543210", "10 Street"));
        var created = (await wsResp.Content.ReadFromJsonAsync<CreateWorkshopResponse>(GarageApiFactory.JsonOptions))!;
        var wsId = created.Workshop.Id;

        using var scopedOwner = GarageApiFactory.WithBearer(factory.CreateClient(), created.Session.AccessToken);

        // Update workshop profile
        var patchResp = await scopedOwner.PatchAsJsonAsync(
            $"/api/workshops/{wsId}",
            new WorkshopProfileRequest("Edge Motors Pro", "+919999999999", "20 Main Street", "Asia/Kolkata", "hi-IN"));
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        var updatedWs = (await patchResp.Content.ReadFromJsonAsync<WorkshopDto>(GarageApiFactory.JsonOptions))!;
        Assert.Equal("Edge Motors Pro", updatedWs.Name);
        Assert.Equal("hi-IN", updatedWs.DocumentLanguage);

        // Create and list invitations
        await scopedOwner.PostAsJsonAsync(
            $"/api/workshops/{wsId}/invitations",
            new InviteStaffRequest("existing@garage.in", WorkshopRole.Manager));
        var listInv = await scopedOwner.GetFromJsonAsync<List<StaffInvitationDto>>(
            $"/api/workshops/{wsId}/invitations",
            GarageApiFactory.JsonOptions);
        Assert.Single(listInv!);

        // Existing registered user accepts invitation while signed in (and mismatched user gets 403)
        await anon.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Mgr", "existing@garage.in"));
        var mgrVer = await factory.EmailSender.WaitForVerificationAsync();
        var mgrSession = (await (await anon.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest("existing@garage.in", mgrVer.Code, "MgrPass123!")))
            .Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;

        Assert.True(factory.EmailSender.Invitations.TryDequeue(out var invMail));

        // Wrong signed-in user trying to accept gets 403
        var wrongAccept = await scopedOwner.PostAsJsonAsync(
            "/api/invitations/accept",
            new AcceptInvitationRequest(invMail!.InvitationToken));
        Assert.Equal(HttpStatusCode.Forbidden, wrongAccept.StatusCode);

        // Matching signed-in user succeeds
        using var mgrClient = GarageApiFactory.WithBearer(factory.CreateClient(), mgrSession.AccessToken);
        var okAccept = await mgrClient.PostAsJsonAsync(
            "/api/invitations/accept",
            new AcceptInvitationRequest(invMail.InvitationToken));
        Assert.Equal(HttpStatusCode.OK, okAccept.StatusCode);
        var mgrScoped = (await okAccept.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
        Assert.Equal(WorkshopRole.Manager, mgrScoped.ActiveWorkshop?.Role);
    }
}
