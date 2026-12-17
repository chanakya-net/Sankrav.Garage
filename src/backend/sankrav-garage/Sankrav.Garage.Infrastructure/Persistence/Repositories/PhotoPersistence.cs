using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Photos.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Photo writes share a lock on the job with other evidence writes and never change its revision.
/// The per-job limit is checked without a lock, so parallel uploads can pass it by at most the
/// phone's upload concurrency (3).
/// </summary>
public sealed class PhotoPersistence(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts) : IPhotoPersistence
{
    public async Task<ErrorOr<PhotoUploadCheck>> CheckUploadAsync(PhotoUploadInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await FindVisibleJobAsync(scope, input.JobId, cancellationToken);
        if (job is null)
        {
            return GarageErrors.Job.NotFound;
        }

        var candidate = JobPhoto.Create(input.PhotoId, job, input.Details, scope.MemberId, input.Now);
        if (candidate.IsError)
        {
            return candidate.Errors;
        }

        var existing = await LoadAsync(scope.WorkshopId, input.PhotoId, cancellationToken);
        if (existing is not null)
        {
            return existing.Photo.HasSameContent(candidate.Value)
                ? new PhotoUploadCheck(existing, null)
                : GarageErrors.Photo.IdTaken;
        }

        if (job.IsWorkLocked)
        {
            return GarageErrors.Job.Closed;
        }

        var count = await dbContext.JobPhotos.CountAsync(
            p => p.WorkshopId == scope.WorkshopId && p.JobId == input.JobId && p.RemovedAt == null,
            cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return count >= JobPhoto.MaxPhotosPerJob
            ? GarageErrors.Photo.LimitReached
            : new PhotoUploadCheck(null, candidate.Value);
    }

    public async Task<ErrorOr<(StoredPhoto Photo, bool Replayed)>> SaveAsync(
        WorkshopScope scope,
        JobPhoto candidate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(candidate);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await LockForEvidenceAsync(scope, candidate.JobId, cancellationToken);
        if (job is null)
        {
            return GarageErrors.Job.NotFound;
        }

        if (job.IsWorkLocked)
        {
            var prior = await LoadAsync(scope.WorkshopId, candidate.Id, cancellationToken);
            return prior is not null && prior.Photo.HasSameContent(candidate) ? (prior, true) : GarageErrors.Job.Closed;
        }

        var p = candidate;
        var inserted = await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO job_photos (id, workshop_id, job_id, kind, content_hash, bytes, width, height, preview_bytes,
                taken_at, taken_at_source, latitude, longitude, location_accuracy_m, location_source, uploaded_at, member_id)
            VALUES ({p.Id}, {p.WorkshopId}, {p.JobId}, {(short)p.Kind}, {p.ContentHash}, {p.Bytes}, {p.Width}, {p.Height},
                {p.PreviewBytes}, {p.TakenAt}, {(short)p.TakenAtSource}, {p.Latitude}, {p.Longitude}, {p.LocationAccuracyM},
                {(short)p.LocationSource}, {p.UploadedAt}, {p.MemberId})
            ON CONFLICT (workshop_id, id) DO NOTHING
            """,
            cancellationToken);
        if (inserted == 0)
        {
            // A racing retry saved it first. It waited on the key, so the row is visible now.
            var existing = await LoadAsync(scope.WorkshopId, p.Id, cancellationToken);
            return existing is not null && existing.Photo.HasSameContent(p)
                ? (existing, true)
                : GarageErrors.Photo.IdTaken;
        }

        await AddUsageAsync(p.WorkshopId, p.UploadedAt, photos: 1, bytes: p.Bytes + p.PreviewBytes, cancellationToken);
        dbContext.JobEvents.Add(JobEvent.Record(
            job,
            JobEventKind.PhotoAdded,
            [new JobFieldChange("photo", null, p.Kind.ToString())],
            scope.MemberId,
            p.UploadedAt));
        await dbContext.SaveChangesAsync(cancellationToken);
        var saved = await LoadAsync(scope.WorkshopId, p.Id, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return (saved!, false);
    }

    public async Task<ErrorOr<IReadOnlyList<StoredPhoto>>> ListAsync(
        WorkshopScope scope,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        if (await FindVisibleJobAsync(scope, jobId, cancellationToken) is null)
        {
            return GarageErrors.Job.NotFound;
        }

        var photos = await (
            from p in dbContext.JobPhotos.AsNoTracking()
            join m in dbContext.WorkshopMembers.AsNoTracking() on new { p.WorkshopId, Id = p.MemberId } equals new { m.WorkshopId, m.Id }
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where p.WorkshopId == scope.WorkshopId && p.JobId == jobId && p.RemovedAt == null && p.PurgedAt == null
            orderby p.TakenAt, p.Id
            select new StoredPhoto(p, u.DisplayName))
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return photos;
    }

    public async Task<ErrorOr<Success>> RemoveAsync(
        WorkshopScope scope,
        Guid jobId,
        Guid photoId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await LockForEvidenceAsync(scope, jobId, cancellationToken);
        var photo = job is null
            ? null
            : await dbContext.JobPhotos.SingleOrDefaultAsync(
                p => p.WorkshopId == scope.WorkshopId && p.JobId == jobId && p.Id == photoId,
                cancellationToken);
        if (job is null || photo is null)
        {
            return GarageErrors.Photo.NotFound;
        }

        if (job.IsWorkLocked)
        {
            return GarageErrors.Job.Closed;
        }

        var removed = photo.Remove(scope.MemberId, now);
        if (removed.IsError)
        {
            return removed.Errors;
        }

        dbContext.JobEvents.Add(JobEvent.Record(
            job,
            JobEventKind.PhotoRemoved,
            [new JobFieldChange("photo", photo.Kind.ToString(), null)],
            scope.MemberId,
            now));
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    public async Task<PhotoStorageUsage> GetStorageUsageAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var days = dbContext.WorkshopStorageDays.AsNoTracking().Where(d => d.WorkshopId == workshopId);
        var usage = await days
            .GroupBy(d => d.WorkshopId)
            .Select(g => new PhotoStorageUsage(
                g.Sum(d => d.PhotosAdded) - g.Sum(d => d.PhotosDeleted),
                g.Sum(d => d.BytesAdded) - g.Sum(d => d.BytesDeleted),
                g.Min(d => (DateOnly?)d.Day)))
            .SingleOrDefaultAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return usage ?? new PhotoStorageUsage(0, 0, null);
    }

    public async Task<IReadOnlyList<JobPhoto>> FindExpiredAsync(
        Guid workshopId,
        DateTimeOffset closedBefore,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var expired = await (
            from p in dbContext.JobPhotos.AsNoTracking()
            join j in dbContext.Jobs.AsNoTracking() on new { p.WorkshopId, Id = p.JobId } equals new { j.WorkshopId, j.Id }
            where p.WorkshopId == workshopId && p.PurgedAt == null && j.ClosedAt != null && j.ClosedAt < closedBefore
            orderby j.ClosedAt, p.Id
            select p)
            .Take(limit)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return expired;
    }

    public async Task MarkPurgedAsync(
        Guid workshopId,
        IReadOnlyCollection<Guid> photoIds,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(photoIds);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var ids = photoIds.ToArray();
        var photos = await dbContext.JobPhotos
            .Where(p => p.WorkshopId == workshopId && ids.Contains(p.Id) && p.PurgedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var photo in photos)
        {
            photo.Purge(now);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        if (photos.Count > 0)
        {
            await AddUsageAsync(
                workshopId,
                now,
                photos: -photos.Count,
                bytes: -photos.Sum(p => (long)p.Bytes + p.PreviewBytes),
                cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlySet<Guid>> FindSavedPhotoIdsAsync(
        Guid workshopId,
        IReadOnlyCollection<Guid> photoIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(photoIds);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var ids = photoIds.ToArray();
        var saved = await dbContext.JobPhotos.AsNoTracking()
            .Where(p => p.WorkshopId == workshopId && ids.Contains(p.Id) && p.PurgedAt == null)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return saved.ToHashSet();
    }

    /// <summary>Positive values count as added, negative as deleted, on the UTC day of <paramref name="at"/>.</summary>
    private async Task AddUsageAsync(Guid workshopId, DateTimeOffset at, int photos, long bytes, CancellationToken cancellationToken)
    {
        var day = DateOnly.FromDateTime(at.UtcDateTime);
        var (added, addedBytes) = photos > 0 ? (photos, bytes) : (0, 0L);
        var (deleted, deletedBytes) = photos < 0 ? (-photos, -bytes) : (0, 0L);
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO workshop_storage_days (workshop_id, day, photos_added, bytes_added, photos_deleted, bytes_deleted)
            VALUES ({workshopId}, {day}, {added}, {addedBytes}, {deleted}, {deletedBytes})
            ON CONFLICT (workshop_id, day) DO UPDATE SET
                photos_added = workshop_storage_days.photos_added + excluded.photos_added,
                bytes_added = workshop_storage_days.bytes_added + excluded.bytes_added,
                photos_deleted = workshop_storage_days.photos_deleted + excluded.photos_deleted,
                bytes_deleted = workshop_storage_days.bytes_deleted + excluded.bytes_deleted
            """,
            cancellationToken);
    }

    private async Task<Job?> LockForEvidenceAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken)
    {
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId)
            .ForShare()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        return job is not null && JobQueries.CanSee(scope, job) ? job : null;
    }

    private async Task<Job?> FindVisibleJobAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken)
    {
        var job = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId, cancellationToken);
        return job is not null && JobQueries.CanSee(scope, job) ? job : null;
    }

    private async Task<StoredPhoto?> LoadAsync(Guid workshopId, Guid photoId, CancellationToken cancellationToken) =>
        await (
            from p in dbContext.JobPhotos.AsNoTracking()
            join m in dbContext.WorkshopMembers.AsNoTracking() on new { p.WorkshopId, Id = p.MemberId } equals new { m.WorkshopId, m.Id }
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where p.WorkshopId == workshopId && p.Id == photoId
            select new StoredPhoto(p, u.DisplayName))
            .SingleOrDefaultAsync(cancellationToken);
}
