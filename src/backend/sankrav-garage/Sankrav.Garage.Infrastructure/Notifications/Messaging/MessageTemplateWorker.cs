using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Infrastructure.Hosting;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>
/// Downloads the published templates once when the API starts. The API does not wait for it, and an unreachable
/// Messages never stops it: the download is tried again every minute until it succeeds.
/// </summary>
public sealed partial class MessageTemplateWorker(IServiceScopeFactory scopes, ILogger<MessageTemplateWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var finished = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        await PeriodicWork.RunAsync(
            RetryInterval,
            runAtStart: true,
            async ct =>
            {
                await using var scope = scopes.CreateAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<MessageTemplateCatalog>().DownloadAsync(ct);
                LogDownloaded(logger, count);
                await finished.CancelAsync();
            },
            ex => LogFailed(logger, ex.GetType().Name),
            finished.Token);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloaded {Count} message templates")]
    private static partial void LogDownloaded(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Message templates were not downloaded ({ExceptionType}); the saved copy stays and the download is retried")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
