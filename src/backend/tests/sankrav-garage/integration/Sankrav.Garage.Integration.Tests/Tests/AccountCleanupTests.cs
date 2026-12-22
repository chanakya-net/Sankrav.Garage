using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class AccountCleanupTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task OneCleanupRemovesEveryExpiredRecordAndKeepsTheRest()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        // More expired attempts than one batch holds. The live attempt, unapplied event and recent event must stay.
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_attempts(handle,expires) SELECT 'old' || n,now()-interval '1 minute' FROM generate_series(1,1200) n;
            INSERT INTO identity_attempts(handle,expires) VALUES('live',now()+interval '1 hour');
            INSERT INTO identity_event_inbox(issuer,event_id,position,digest,payload,received,applied) VALUES
              ('i','old',1,'d','p',now()-interval '40 days',now()-interval '40 days'),
              ('i','recent',2,'d','p',now(),now()),
              ('i','unapplied',3,'d','p',now()-interval '40 days',NULL);
            """);

        await scope.ServiceProvider.GetRequiredService<AccountMaintenance>().RunAsync(default);
        Assert.Equal(1201, await CountAttemptsAsync(context));

        await scope.ServiceProvider.GetRequiredService<AccountCleanup>().RunAsync(default);
        Assert.Equal(1, await CountAttemptsAsync(context));
        Assert.Equal(["recent", "unapplied"], await context.Database.SqlQuery<string>($"""
            SELECT event_id AS "Value" FROM identity_event_inbox
            """).OrderBy(id => id).ToListAsync());
    }

    [Fact]
    public async Task ConfiguredLogLevelsSilenceRoutineSqlAndRequestsButKeepGarageMessages()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var loggers = factory.Services.GetRequiredService<ILoggerFactory>();

        foreach (var noisy in new[] { "Microsoft.EntityFrameworkCore.Database.Command", "Microsoft.AspNetCore.Hosting.Diagnostics" })
        {
            var logger = loggers.CreateLogger(noisy);
            Assert.False(logger.IsEnabled(LogLevel.Information));
            Assert.True(logger.IsEnabled(LogLevel.Warning));
        }

        Assert.True(loggers.CreateLogger("Sankrav.Garage.Infrastructure").IsEnabled(LogLevel.Information));
    }

    private static Task<int> CountAttemptsAsync(GarageDbContext context) =>
        context.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM identity_attempts""").SingleAsync();
}
