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

    /// <summary>Of the given IDs, those that have a row (removed or not). Used by the orphan cleanup.</summary>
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
