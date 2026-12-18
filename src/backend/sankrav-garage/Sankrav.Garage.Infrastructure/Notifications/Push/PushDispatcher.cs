using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Hosting;

namespace Sankrav.Garage.Infrastructure.Notifications.Push;

/// <summary>
/// Pushes committed staff alerts. Each run finds the workshops with work, then per workshop (own scope, own failure
/// boundary): plans new alerts (one ledger row per binding), fails claims abandoned by a crash, claims small batches
/// of due rows after re-checking them, sends outside any transaction, and records each batch's results before the
/// next claim. Safe to run on several replicas at once (SKIP LOCKED claims).
/// </summary>
public sealed partial class PushDispatcher(
    IServiceScopeFactory scopes,
    IPushSender sender,
    TimeProvider time,
    ILogger<PushDispatcher> logger)
{
    /// <summary>
    /// One pass over every workshop with work. Returns how many pushes were sent. Each workshop runs in its own scope
    /// (a fresh DbContext) and its own failure boundary: one workshop's lock timeout or database error is logged and
    /// the pass goes on to the next workshop.
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> workshops;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<PushDispatchStore>();
            workshops = await store.FindWorkshopsWithWorkAsync(time.GetUtcNow(), cancellationToken);
        }

        var sent = 0;
        foreach (var workshopId in workshops)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sent += await RunIsolatedAsync(workshopId, cancellationToken);
        }

        return sent;
    }

    private async Task<int> RunIsolatedAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<PushDispatchStore>();
            return await RunWorkshopAsync(store, workshopId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Claimed rows whose results could not be written stay Sending and are swept after SendingLease.
            LogWorkshopFailed(logger, ex.GetType().Name);
            return 0;
        }
    }

    /// <summary>
    /// Plans, sweeps abandoned claims, then sends in small claims (each recorded before the next is taken), up to
    /// MaxSendsPerWorkshopRun per pass so a busy workshop cannot hold up the others; the rest is due next pass.
    /// </summary>
    private async Task<int> RunWorkshopAsync(PushDispatchStore store, Guid workshopId, CancellationToken cancellationToken)
    {
        await store.PlanAsync(workshopId, time.GetUtcNow(), cancellationToken);
        await store.AbandonStaleClaimsAsync(workshopId, time.GetUtcNow(), cancellationToken);
        // The budget counts every due row a claim re-checked, suppressed ones included, so it also bounds the work; a
        // claim with suppressed rows is not mistaken for the last one: only a claim that found fewer rows than it
        // asked for ends the pass.
        var sent = 0;
        var scanned = 0;
        while (scanned < PushDispatchStore.MaxSendsPerWorkshopRun && !cancellationToken.IsCancellationRequested)
        {
            var limit = Math.Min(PushDispatchStore.ClaimBatchSize, PushDispatchStore.MaxSendsPerWorkshopRun - scanned);
            var claim = await store.ClaimAsync(workshopId, time.GetUtcNow(), limit, cancellationToken);
            scanned += claim.Scanned;
            if (claim.Attempts.Count > 0)
            {
                sent += await SendBatchAsync(store, workshopId, claim.Attempts, cancellationToken);
            }

            if (claim.Scanned < limit)
            {
                break;
            }
        }

        return sent;
    }

    private async Task<int> SendBatchAsync(
        PushDispatchStore store,
        Guid workshopId,
        IReadOnlyList<PushAttempt> attempts,
        CancellationToken cancellationToken)
    {
        var results = new List<PushAttemptResult>(attempts.Count);
        foreach (var attempt in attempts)
        {
            // After a shutdown request the remaining claims are released, never sent: they are due again next run.
            var outcome = cancellationToken.IsCancellationRequested ? null : await SendAsync(attempt, cancellationToken);
            results.Add(new PushAttemptResult(attempt, outcome));
        }

        // The results are written even when shutting down, so nothing is left claimed by mistake.
        await store.RecordAsync(workshopId, results, time.GetUtcNow(), CancellationToken.None);
        var sent = results.Count(r => r.Outcome == PushSendOutcome.Sent);
        LogBatch(logger, attempts.Count, sent);
        return sent;
    }

    private async Task<PushSendOutcome?> SendAsync(PushAttempt attempt, CancellationToken cancellationToken)
    {
        try
        {
            return await sender.SendAsync(new PushMessage(attempt.Token, attempt.BindingId, attempt.AlertId), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The request may have left; it is counted as a transient failure, never released for a blind resend.
            return PushSendOutcome.Transient;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Any other failure, including a cancellation the sender raised by itself (a timeout of its own), is
            // recorded as transient: never thrown past the batch, which would leave its claims unrecorded.
            LogSendFailed(logger, ex.GetType().Name);
            return PushSendOutcome.Transient;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Push dispatch attempted {Attempted} pushes; {Sent} sent.")]
    private static partial void LogBatch(ILogger logger, int attempted, int sent);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push send failed ({ExceptionType}); will retry.")]
    private static partial void LogSendFailed(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push dispatch for one workshop failed ({ExceptionType}); retries next run.")]
    private static partial void LogWorkshopFailed(ILogger logger, string exceptionType);
}

/// <summary>Runs the push dispatcher every few seconds. Registered only when Firebase is configured.</summary>
public sealed partial class PushDispatchWorker(
    PushDispatcher dispatcher,
    IOptions<PushOptions> options,
    ILogger<PushDispatchWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicWork.RunAsync(
            TimeSpan.FromSeconds(options.Value.PollIntervalSeconds),
            runAtStart: true,
            dispatcher.RunOnceAsync,
            ex => LogFailed(logger, ex.GetType().Name),
            stoppingToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push dispatch run failed ({ExceptionType}); retries next run.")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
