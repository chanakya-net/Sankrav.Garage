using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Infrastructure.Documents;
using Sankrav.Garage.Infrastructure.Hosting;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>Background workers survive any failed run, including a cancellation the host did not ask for.</summary>
public sealed class WorkerResilienceTests
{
    [Fact]
    public async Task PeriodicWork_KeepsRunning_AfterFailuresAndNonShutdownCancellations()
    {
        var runs = 0;
        var failures = new List<string>();
        using var stop = new CancellationTokenSource();
        var loop = PeriodicWork.RunAsync(
            TimeSpan.FromMilliseconds(20),
            runAtStart: true,
            _ => Interlocked.Increment(ref runs) % 2 == 0
                ? throw new OperationCanceledException("a timeout inside the run")
                : throw new InvalidOperationException("database down"),
            ex => { lock (failures) { failures.Add(ex.GetType().Name); } },
            stop.Token);

        await WaitUntilAsync(() => Volatile.Read(ref runs) >= 4);
        Assert.False(loop.IsCompleted);
        await stop.CancelAsync();
        await loop;
        lock (failures)
        {
            Assert.Contains(nameof(OperationCanceledException), failures);
            Assert.Contains(nameof(InvalidOperationException), failures);
        }
    }

    [Fact]
    public async Task PeriodicWork_EndsQuietly_OnHostShutdown()
    {
        var failures = 0;
        using var stop = new CancellationTokenSource();
        var loop = PeriodicWork.RunAsync(
            TimeSpan.FromHours(1),
            runAtStart: true,
            ct => Task.Delay(Timeout.Infinite, ct),
            _ => Interlocked.Increment(ref failures),
            stop.Token);

        await stop.CancelAsync();
        await loop;
        Assert.True(loop.IsCompletedSuccessfully);
        Assert.Equal(0, failures);
    }

    [Fact]
    public async Task ApprovalExpiryWorker_KeepsRunning_WhenARunIsCancelledByAnythingButShutdown()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddScoped<IApprovalPersistence>(_ => Throw<IApprovalPersistence>(ref calls));
        await using var provider = services.BuildServiceProvider();
        var expiry = new ApprovalExpiry(
            provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            NullLogger<ApprovalExpiry>.Instance);
        using var worker = new ApprovalExpiryWorker(expiry, NullLogger<ApprovalExpiryWorker>.Instance);

        await AssertSurvivesFirstRunAsync(worker, () => Volatile.Read(ref calls));
    }

    [Fact]
    public async Task DocumentLinkCleanupWorker_KeepsRunning_WhenARunIsCancelledByAnythingButShutdown()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddScoped<IDocumentPersistence>(_ => Throw<IDocumentPersistence>(ref calls));
        await using var provider = services.BuildServiceProvider();
        var cleanup = new DocumentLinkCleanup(
            provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            NullLogger<DocumentLinkCleanup>.Instance);
        using var worker = new DocumentLinkCleanupWorker(cleanup, NullLogger<DocumentLinkCleanupWorker>.Instance);

        await AssertSurvivesFirstRunAsync(worker, () => Volatile.Read(ref calls));
    }

    private static T Throw<T>(ref int calls)
    {
        Interlocked.Increment(ref calls);
        throw new OperationCanceledException("a timeout inside the run");
    }

    private static async Task AssertSurvivesFirstRunAsync(BackgroundService worker, Func<int> calls)
    {
        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => calls() >= 1);
        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);

        Assert.False(worker.ExecuteTask!.IsCompleted);
        await worker.StopAsync(TestContext.Current.CancellationToken);
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}
