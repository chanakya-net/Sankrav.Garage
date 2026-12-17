using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Documents.Abstractions;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>
/// Ends expired and post-delivery share links, clears their secrets and email, writes job history events,
/// and deletes expired viewing sessions for live links.
/// </summary>
public sealed partial class DocumentLinkCleanup(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<DocumentLinkCleanup> logger)
{
    public async Task<DocumentCleanupCounts> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var persistence = scope.ServiceProvider.GetRequiredService<IDocumentPersistence>();
        var result = await persistence.CleanupExpiredAsync(time.GetUtcNow(), cancellationToken);
        if (result.LinksEnded > 0 || result.SessionsDeleted > 0 || result.StaleQueuedEmailsFailed > 0)
        {
            LogCleaned(logger, result.LinksEnded, result.SessionsDeleted, result.StaleQueuedEmailsFailed);
        }

        return result;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Document link cleanup ended {LinksEnded} links, deleted {SessionsDeleted} sessions, failed {StaleQueued} stuck emails.")]
    private static partial void LogCleaned(ILogger logger, int linksEnded, int sessionsDeleted, int staleQueued);
}

/// <summary>Runs document link, viewing-session, and stuck-queued-email cleanup every 15 minutes.</summary>
public sealed partial class DocumentLinkCleanupWorker(
    DocumentLinkCleanup cleanup,
    ILogger<DocumentLinkCleanupWorker> logger) : BackgroundService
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
                    await cleanup.RunOnceAsync(stoppingToken);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Document link cleanup run failed ({ExceptionType}); retries next run.")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}

/// <summary>
/// Removes unreferenced document blobs (e.g. photo copies left behind when a revision check failed
/// before saving a document version) once older than 24 hours.
/// </summary>
public sealed partial class OrphanDocumentBlobCleanup(
    IServiceScopeFactory scopes,
    IDocumentBlobStore store,
    TimeProvider time,
    ILogger<OrphanDocumentBlobCleanup> logger)
{
    public static readonly TimeSpan MinimumAge = TimeSpan.FromDays(1);
    private const int IdsPerQuery = 500;

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var byWorkshop = new Dictionary<Guid, List<(string Key, Guid DocumentId)>>();
        await foreach (var key in store.ListDocumentKeysCreatedBeforeAsync(time.GetUtcNow() - MinimumAge, cancellationToken))
        {
            if (DocumentBlobKeys.TryParse(key, out var workshopId, out var documentId))
            {
                if (!byWorkshop.TryGetValue(workshopId, out var list))
                {
                    byWorkshop[workshopId] = list = [];
                }

                list.Add((key, documentId));
            }
        }

        var deleted = 0;
        foreach (var (workshopId, files) in byWorkshop)
        {
            deleted += await CleanWorkshopAsync(workshopId, files, cancellationToken);
        }

        if (deleted > 0)
        {
            LogDeleted(logger, deleted);
        }

        return deleted;
    }

    private async Task<int> CleanWorkshopAsync(
        Guid workshopId,
        List<(string Key, Guid DocumentId)> files,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var persistence = scope.ServiceProvider.GetRequiredService<IDocumentPersistence>();
        var saved = new HashSet<Guid>();
        foreach (var chunk in files.Select(f => f.DocumentId).Distinct().Chunk(IdsPerQuery))
        {
            saved.UnionWith(await persistence.FindSavedDocumentIdsAsync(workshopId, chunk, cancellationToken));
        }

        var deleted = 0;
        foreach (var (key, documentId) in files.Where(f => !saved.Contains(f.DocumentId)))
        {
            await store.DeleteIfExistsAsync(key, cancellationToken);
            deleted++;
        }

        return deleted;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Orphan document blob cleanup deleted {Count} unreferenced files.")]
    private static partial void LogDeleted(ILogger logger, int count);
}

public sealed partial class OrphanDocumentBlobCleanupWorker(
    OrphanDocumentBlobCleanup cleanup,
    ILogger<OrphanDocumentBlobCleanupWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                try
                {
                    await cleanup.RunOnceAsync(stoppingToken);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orphan document blob cleanup failed ({ExceptionType}); retries next run.")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
