using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Sankrav.Identity.AspNetCore;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class IdentityLoadTests(SharedPostgresFixture postgres, ITestOutputHelper output)
{
    [Fact]
    public async Task ReturningSignInUsesOneStatusCall()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        const string email = "staff@sample.test";
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", email, "Sunrise Motors");
        var load = Environment.GetEnvironmentVariable("GARAGE_SSO_LOAD") == "1";
        accounts.StatusDelay = TimeSpan.FromMilliseconds(20);
        var times = new double[load ? 1000 : 3];
        for (var i = 0; i < times.Length; i++)
        {
            using var browser = await SyntheticAccounts.BrowserAsync(factory);
            var (tabSecret, path) = await accounts.StartAsync(browser, "Asha", email);
            await SyntheticAccounts.CallbackAsync(browser, path);
            var before = accounts.StatusCalls;
            var start = Stopwatch.GetTimestamp();
            using var result = await browser.PostAsJsonAsync("/api/identity/complete", new { tabSecret });
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Assert.Equal(before + 1, accounts.StatusCalls);
            var body = await result.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("signed-in", body.GetProperty("outcome").GetString());
            Assert.Equal(owner.Workshop.Id, body.GetProperty("session").GetProperty("activeWorkshop").GetProperty("workshopId").GetGuid());
            Assert.Equal("Owner", body.GetProperty("session").GetProperty("activeWorkshop").GetProperty("role").GetString());
            factory.LogSink.Events.Clear();
        }

        Array.Sort(times);
        var p95 = times[(int)Math.Ceiling(times.Length * 0.95) - 1];
        output.WriteLine($"Completions {times.Length}, p95 {p95:F2}ms including simulated 20ms status latency.");
        if (load)
        {
            Assert.True(p95 < 170);
        }
    }

    [Fact]
    public async Task BoundedEventAndSignalBacklog()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var load = Environment.GetEnvironmentVariable("GARAGE_SSO_LOAD") == "1";
        var signals = load ? 1000 : 17;
        var batches = load ? 100 : 2;
        // Warm the same host with an equal first wave before measuring steady-state memory.
        var warmup = load ? batches : 1;
        if (load)
        {
            await SeedAsync(factory, signals);
        }

        for (var i = 0; i < warmup; i++)
        {
            await BatchAsync(factory, i);
        }

        await SeedAsync(factory, signals);
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        var initial = process.WorkingSet64;
        for (var i = warmup; i < warmup + batches; i++)
        {
            await BatchAsync(factory, i);
        }

        process.Refresh();
        var final = process.WorkingSet64;
        output.WriteLine($"Backlog {signals} signals, {batches * 100} events. Test host RSS {initial} -> {final}.");
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        Assert.Equal(100 * (batches + warmup), (await context.Set<EventStream>().SingleAsync()).Position);
        Assert.Equal(0, await context.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM identity_signals WHERE due IS NOT NULL
            """).SingleAsync());
    }

    private static async Task SeedAsync(GarageApiFactory factory, int signals)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        await db.Database.ExecuteSqlAsync($"""
            WITH users AS (
                INSERT INTO staff_users(id,display_name,email_verified,phone_verified,security_version,
                    is_active,created_at,updated_at,centrally_blocked,minimum_revision)
                SELECT gen_random_uuid(),'Test',true,false,1,true,now(),now(),false,0 FROM generate_series(1,{signals}) RETURNING id
            ), links AS (
                INSERT INTO identity_links(id,staff_user_id,issuer,subject,linked_at,retired,profile_version,contact_version,projected_at)
                SELECT gen_random_uuid(), id,'https://accounts.sankrav.test:8443',id::text,now(),false,0,1,0 FROM users RETURNING id
            ) INSERT INTO identity_signals(link_id,kind,id,due) SELECT id,'LinkEstablished',gen_random_uuid(),now() FROM links
            """);
    }

    private static async Task BatchAsync(GarageApiFactory factory, int batch)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IIdentityInbox>();
        var events = Enumerable.Range(1, 100).Select(i => new LifecycleEvent(
            Guid.NewGuid().ToString("D"), batch * 100 + i, 1, "unlinked-person", "ProfileChanged", 1,
            JsonSerializer.SerializeToElement(new { profileVersion = batch * 100 + i }))).ToArray();
        Assert.True(await inbox.CommitAsync(new Delivery("https://accounts.sankrav.test:8443", "garage", 1, 2, events), default));
        await scope.ServiceProvider.GetRequiredService<AccountMaintenance>().RunAsync(default);
        factory.LogSink.Events.Clear();
    }
}
