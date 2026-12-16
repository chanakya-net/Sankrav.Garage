using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Photos;

namespace Sankrav.Garage.Application.Features.Photos.Abstractions;

public sealed record PhotoUploadInput(WorkshopScope Scope, Guid JobId, Guid PhotoId, PhotoDetails Details, DateTimeOffset Now);

/// <summary>A saved photo with the name of the person who took it.</summary>
public sealed record StoredPhoto(JobPhoto Photo, string TakenByName);

/// <summary>Either a photo already saved under the ID with the same content, or a new photo ready to store.</summary>
public sealed record PhotoUploadCheck(StoredPhoto? Existing, JobPhoto? Candidate);

public interface IPhotoPersistence
{
    /// <summary>
    /// Checks access, the ID and the per-job limit in a short read-only transaction, so no transaction
    /// stays open while the file is uploaded to storage.
    /// </summary>
    Task<ErrorOr<PhotoUploadCheck>> CheckUploadAsync(PhotoUploadInput input, CancellationToken cancellationToken);

    /// <summary>Saves the row and its history event once the files are stored. A racing retry replays.</summary>
    Task<ErrorOr<(StoredPhoto Photo, bool Replayed)>> SaveAsync(
        WorkshopScope scope,
        JobPhoto candidate,
        CancellationToken cancellationToken);

    Task<ErrorOr<IReadOnlyList<StoredPhoto>>> ListAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Photos stored and bytes in use for one workshop, from the daily storage rows.</summary>
    Task<PhotoStorageUsage> GetStorageUsageAsync(Guid workshopId, CancellationToken cancellationToken);

    /// <summary>Retention: photos not yet deleted whose job closed before <paramref name="closedBefore"/>.</summary>
    Task<IReadOnlyList<JobPhoto>> FindExpiredAsync(
        Guid workshopId,
        DateTimeOffset closedBefore,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Retention: records that the files are gone, drops the location, and counts the bytes freed.</summary>
    Task MarkPurgedAsync(Guid workshopId, IReadOnlyCollection<Guid> photoIds, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Of the given IDs, those whose row still needs its files (removed or not, but not purged). Used by the
    /// orphan cleanup, which also deletes any file retention failed to delete after purging the row.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindSavedPhotoIdsAsync(
        Guid workshopId,
        IReadOnlyCollection<Guid> photoIds,
        CancellationToken cancellationToken);

    Task<ErrorOr<Success>> RemoveAsync(
        WorkshopScope scope,
        Guid jobId,
        Guid photoId,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

/// <summary>Photos and bytes (photo plus preview) in storage now, and when the first one was added.</summary>
public sealed record PhotoStorageUsage(int Photos, long Bytes, DateOnly? Since);
