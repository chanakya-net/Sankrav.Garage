using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>Ends approval requests past their end time, removes ended viewing sessions and fails stuck emails.</summary>
public sealed partial class ApprovalExpiry(IServiceScopeFactory scopes, TimeProvider time, ILogger<ApprovalExpiry> logger)
{
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var persistence = scope.ServiceProvider.GetRequiredService<IApprovalPersistence>();
        var now = time.GetUtcNow();
        var ended = await persistence.ExpireDueAsync(now, cancellationToken);
        if (ended > 0)
        {
            LogExpired(logger, ended);
        }

        var failed = await persistence.FailStaleQueuedEmailsAsync(now, cancellationToken);
        if (failed > 0)
        {
            LogStaleEmails(logger, failed);
        }

        return ended;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Approval expiry ended {Count} requests.")]
    private static partial void LogExpired(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Marked {Count} approval emails stuck in queued as failed.")]
    private static partial void LogStaleEmails(ILogger logger, int count);
}

/// <summary>Runs approval expiry every 15 minutes.</summary>
public sealed partial class ApprovalExpiryWorker(ApprovalExpiry expiry, ILogger<ApprovalExpiryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                try
                {
                    await expiry.RunOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogFailed(logger, ex.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful host shutdown.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Approval expiry run failed ({ExceptionType}); retries next run.")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
