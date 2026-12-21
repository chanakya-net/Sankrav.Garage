using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class IdentityBudgetTests(SharedPostgresFixture postgres, ITestOutputHelper output)
{
    [Fact]
    public async Task FreshSessionUsesOneAuthorityQuery()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var counter = new Counter(new HttpContextAccessor());
        var actor = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "budget@example.org", "Budget");
        await using var measured = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<GarageDbContext>(o => o.AddInterceptors(counter))));
        using var client = GarageApiFactory.WithBearer(measured.CreateClient(), actor.Session.AccessToken);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        foreach (var route in new[] { "/api/auth/me", $"/api/workshops/{actor.Workshop.Id}", "/api/jobs" })
        {
            counter.Count = 0;
            using var response = await client.GetAsync(route);
            response.EnsureSuccessStatusCode();
            output.WriteLine($"{route}: {counter.Count} EF commands");
            Assert.Equal(route.StartsWith("/api/workshops/", StringComparison.Ordinal) ? 4 : 5, counter.Count);
        }

        output.WriteLine($"Warm test host RSS {process.WorkingSet64}");
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.GetStringAsync("/api/auth/me")));
        process.Refresh();
        output.WriteLine($"After burst RSS {process.WorkingSet64}");
    }

    private sealed class Counter(IHttpContextAccessor http) : DbCommandInterceptor
    {
        internal int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (http.HttpContext is not null)
            {
                Interlocked.Increment(ref Count);
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (http.HttpContext is not null)
            {
                Interlocked.Increment(ref Count);
            }

            return ValueTask.FromResult(result);
        }
    }
}
