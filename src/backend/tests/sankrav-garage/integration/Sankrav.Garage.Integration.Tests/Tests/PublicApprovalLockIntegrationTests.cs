using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Persistence.Repositories;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>The identity check locks the job row before the request, like every staff write and the answer.</summary>
[Collection("Garage Integration")]
public sealed class PublicApprovalLockIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task IdentityCheck_WaitsForTheJobRow_SoItCannotRaceCompletion()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job) = await Stage5.SetupJobAsync(factory, "wc-verify@g.in", "KL07WC0006", "verify@gmail.com");
        var (path, _, _) = await ApprovalPage.EstimateAndSendAsync(factory, owner.Client, job.Id, ("Brake pads", 180_000));
        var tokens = factory.Services.GetRequiredService<IOpaqueTokenPrimitives>();
        var input = new PublicVerifyInput(
            tokens.HashToken(path[(path.LastIndexOf('/') + 1)..]),
            (_, _) => true,
            tokens.CreateToken(32),
            DateTimeOffset.UtcNow);

        var error = await VerifyWhileJobIsLockedAsync(db.RuntimeConnectionString, owner.Session.ActiveWorkshop!.WorkshopId, job.Id, input);

        Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
    }

    private static async Task<PostgresException> VerifyWhileJobIsLockedAsync(
        string connectionString,
        Guid workshopId,
        Guid jobId,
        PublicVerifyInput input)
    {
        var options = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(RowLockCommandInterceptor.Instance)
            .Options;
        await using var completing = new GarageDbContext(options);
        await using var verifying = new GarageDbContext(options);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var tx = await completing.BeginWorkshopTransactionAsync(workshopId, limit.Token);
        var held = await completing.Jobs.Where(j => j.Id == jobId).ForNoKeyUpdate().LockSingleOrDefaultAsync(completing, limit.Token);
        Assert.NotNull(held);

        var waits = new DatabaseLockTimeouts(Options.Create(new DatabaseLockOptions { Brief = TimeSpan.FromMilliseconds(100) }));
        var store = new PublicApprovalStore(verifying, waits);
        return await Assert.ThrowsAsync<PostgresException>(() => store.VerifyAsync(input, limit.Token));
    }
}
