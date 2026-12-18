namespace Sankrav.Garage.Infrastructure.Hosting;

/// <summary>
/// The loop every background worker runs: one run at start (unless told to wait for the first tick), then one per
/// tick, until the host stops. A failed run, of any exception type and including a cancellation the host did not
/// ask for (a timeout inside the run), is handed to <c>onFailure</c> (which logs only its type, through the redacted
/// logging path) and the next tick runs again: a worker never stops the host. Only host shutdown ends the loop.
/// </summary>
public static class PeriodicWork
{
    public static async Task RunAsync(
        TimeSpan interval,
        bool runAtStart,
        Func<CancellationToken, Task> work,
        Action<Exception> onFailure,
        CancellationToken stoppingToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(onFailure);
        using var timer = new PeriodicTimer(interval);
        try
        {
            if (runAtStart)
            {
                await RunOnceAsync(work, onFailure, stoppingToken);
            }

            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunOnceAsync(work, onFailure, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful host shutdown.
        }
    }

    private static async Task RunOnceAsync(Func<CancellationToken, Task> work, Action<Exception> onFailure, CancellationToken stoppingToken)
    {
        try
        {
            await work(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            onFailure(ex);
        }
    }
}
