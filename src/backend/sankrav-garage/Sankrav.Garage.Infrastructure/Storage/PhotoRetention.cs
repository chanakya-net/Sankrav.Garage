using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Photos.Abstractions;

namespace Sankrav.Garage.Infrastructure.Storage;

/// <summary>
/// Section <c>PhotoRetention</c>. Off until the workshop owners decide how long photos are kept (stage 3
/// open question); the storage measure runs regardless.
/// </summary>
public sealed class PhotoRetentionOptions
{
    public const string SectionName = "PhotoRetention";

    public bool Enabled { get; init; }

    /// <summary>Days after a job is closed (delivered or cancelled) before its photos are deleted.</summary>
    public int KeepDaysAfterClose { get; init; } = 365;
}

/// <summary>
/// Deletes the photo, the preview and the location of photos on jobs closed longer ago than the setting.
/// Open jobs are never touched. Workshops are found from the stored files, so no query crosses workshops.
/// </summary>
public sealed partial class PhotoRetention(
    IServiceScopeFactory scopes,
    IPhotoBlobStore store,
    IOptions<PhotoRetentionOptions> options,
    TimeProvider time,
    ILogger<PhotoRetention> logger)
{
    private const int BatchSize = 200;

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || settings.KeepDaysAfterClose < 1)
        {
            return 0;
        }

        var cutoff = time.GetUtcNow() - TimeSpan.FromDays(settings.KeepDaysAfterClose);
        var workshops = new HashSet<Guid>();
        await foreach (var key in store.ListKeysCreatedBeforeAsync(cutoff, cancellationToken))
        {
            if (PhotoBlobKeys.TryParse(key, out var workshopId, out _))
            {
                workshops.Add(workshopId);
            }
        }

        var deleted = 0;
        foreach (var workshopId in workshops)
        {
            deleted += await PurgeWorkshopAsync(workshopId, cutoff, cancellationToken);
        }

        if (deleted > 0)
        {
            LogDeleted(logger, deleted);
        }

        return deleted;
    }

    private async Task<int> PurgeWorkshopAsync(Guid workshopId, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var persistence = scope.ServiceProvider.GetRequiredService<IPhotoPersistence>();
        var total = 0;
        while (true)
        {
            var expired = await persistence.FindExpiredAsync(workshopId, cutoff, BatchSize, cancellationToken);
            if (expired.Count == 0)
            {
                return total;
            }

            // Rows first: the location goes and the measure drops even if a file delete fails below.
            // A file left behind has a purged row, so orphan cleanup removes it on its next run.
            await persistence.MarkPurgedAsync(workshopId, expired.Select(p => p.Id).ToArray(), time.GetUtcNow(), cancellationToken);
            foreach (var photo in expired)
            {
                await store.DeleteIfExistsAsync(PhotoBlobKeys.Photo(workshopId, photo.JobId, photo.Id), cancellationToken);
                await store.DeleteIfExistsAsync(PhotoBlobKeys.Preview(workshopId, photo.JobId, photo.Id), cancellationToken);
            }

            total += expired.Count;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo retention deleted {Count} photos")]
    private static partial void LogDeleted(ILogger logger, int count);
}

/// <summary>Runs retention once a day. It does nothing while <c>PhotoRetention:Enabled</c> is false.</summary>
public sealed partial class PhotoRetentionWorker(PhotoRetention retention, ILogger<PhotoRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        do
        {
            try
            {
                await retention.RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is PhotoStorageUnavailableException or InvalidOperationException
                or Npgsql.NpgsqlException or TimeoutException)
            {
                LogFailed(logger, ex.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo retention run failed ({ExceptionType}); it retries tomorrow")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
