using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Photos.Abstractions;

namespace Sankrav.Garage.Infrastructure.Storage;

/// <summary>
/// Deletes stored files that never got a database row: the upload stored the file, then the row was not
/// saved (the request failed or the phone gave up). Files younger than a day are left alone, because a
/// retry may still save the row. Each workshop's rows are read inside that workshop's RLS scope.
/// Lists the whole container, which is fine at pilot scale; see the architecture doc for the scale-up plan.
/// </summary>
public sealed partial class OrphanPhotoCleanup(
    IServiceScopeFactory scopes,
    IPhotoBlobStore store,
    TimeProvider time,
    ILogger<OrphanPhotoCleanup> logger)
{
    public static readonly TimeSpan MinimumAge = TimeSpan.FromDays(1);

    /// <summary>Keeps each ID list well inside PostgreSQL's parameter limit.</summary>
    private const int IdsPerQuery = 500;

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var byWorkshop = new Dictionary<Guid, List<(string Key, Guid PhotoId)>>();
        await foreach (var key in store.ListKeysCreatedBeforeAsync(time.GetUtcNow() - MinimumAge, cancellationToken))
        {
            if (PhotoBlobKeys.TryParse(key, out var workshopId, out var photoId))
            {
                if (!byWorkshop.TryGetValue(workshopId, out var list))
                {
                    byWorkshop[workshopId] = list = [];
                }

                list.Add((key, photoId));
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
        List<(string Key, Guid PhotoId)> files,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var persistence = scope.ServiceProvider.GetRequiredService<IPhotoPersistence>();
        var saved = new HashSet<Guid>();
        foreach (var chunk in files.Select(f => f.PhotoId).Distinct().Chunk(IdsPerQuery))
        {
            saved.UnionWith(await persistence.FindSavedPhotoIdsAsync(workshopId, chunk, cancellationToken));
        }

        var deleted = 0;
        foreach (var (key, photoId) in files.Where(f => !saved.Contains(f.PhotoId)))
        {
            await store.DeleteIfExistsAsync(key, cancellationToken);
            deleted++;
        }

        return deleted;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo cleanup deleted {Count} files that had no record")]
    private static partial void LogDeleted(ILogger logger, int count);
}

/// <summary>Runs the orphan cleanup every six hours while photo storage is switched on.</summary>
public sealed partial class OrphanPhotoCleanupWorker(OrphanPhotoCleanup cleanup, ILogger<OrphanPhotoCleanupWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await cleanup.RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is PhotoStorageUnavailableException or InvalidOperationException
                or Npgsql.NpgsqlException or TimeoutException)
            {
                LogFailed(logger, ex.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo cleanup run failed ({ExceptionType}); it retries next run")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
