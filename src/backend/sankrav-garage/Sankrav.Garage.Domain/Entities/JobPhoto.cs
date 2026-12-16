using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Photos;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// A photo on a job. The ID is made on the phone so a retry saves the photo once. Photos never
/// change the job revision. A removed photo is hidden, never deleted, until retention deletes it.
/// </summary>
public sealed class JobPhoto
{
    public const int MaxPhotosPerJob = 60;
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxPreviewBytes = 200 * 1024;
    public const int MaxLongSide = 2560;
    public const int MaxPreviewLongSide = 512;

    private JobPhoto()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public PhotoKind Kind { get; private set; }
    public string ContentHash { get; private set; } = string.Empty;
    public int Bytes { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int PreviewBytes { get; private set; }
    public DateTimeOffset TakenAt { get; private set; }
    public PhotoTimeSource TakenAtSource { get; private set; }
    public decimal? Latitude { get; private set; }
    public decimal? Longitude { get; private set; }
    public decimal? LocationAccuracyM { get; private set; }
    public PhotoLocationSource LocationSource { get; private set; }

    /// <summary>Server time. Never set by the phone.</summary>
    public DateTimeOffset UploadedAt { get; private set; }

    public Guid MemberId { get; private set; }
    public DateTimeOffset? RemovedAt { get; private set; }
    public Guid? RemovedByMemberId { get; private set; }

    /// <summary>Set when retention deleted the files and the location. The row stays for the job history.</summary>
    public DateTimeOffset? PurgedAt { get; private set; }

    public bool PhoneClockLooksWrong => TakenAt > UploadedAt + PhotoEvidence.ClockSkewAllowance;

    public PhotoEvidence Evidence =>
        new(TakenAt, TakenAtSource, Latitude, Longitude, LocationAccuracyM, LocationSource);

    public static ErrorOr<JobPhoto> Create(Guid photoId, Job job, PhotoDetails details, Guid memberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(details);
        if (photoId == Guid.Empty || !Enum.IsDefined(details.Kind))
        {
            return GarageErrors.Photo.InvalidFile;
        }

        var file = details.File;
        if (file.Bytes is < 1 or > MaxBytes || file.PreviewBytes is < 1 or > MaxPreviewBytes
            || file.Width < 1 || file.Height < 1 || Math.Max(file.Width, file.Height) > MaxLongSide
            || file.ContentHash.Length != 64)
        {
            return GarageErrors.Photo.InvalidFile;
        }

        var evidence = PhotoEvidence.Create(details.Evidence);
        if (evidence.IsError)
        {
            return evidence.Errors;
        }

        var e = evidence.Value;
        return new JobPhoto
        {
            Id = photoId,
            WorkshopId = job.WorkshopId,
            JobId = job.Id,
            Kind = details.Kind,
            ContentHash = file.ContentHash,
            Bytes = file.Bytes,
            Width = file.Width,
            Height = file.Height,
            PreviewBytes = file.PreviewBytes,
            TakenAt = e.TakenAt,
            TakenAtSource = e.TakenAtSource,
            Latitude = e.Latitude,
            Longitude = e.Longitude,
            LocationAccuracyM = e.LocationAccuracyM,
            LocationSource = e.LocationSource,
            UploadedAt = now,
            MemberId = memberId,
        };
    }

    /// <summary>A retry is the same photo only if every field the phone sent is the same.</summary>
    public bool HasSameContent(JobPhoto other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return JobId == other.JobId
            && MemberId == other.MemberId
            && Kind == other.Kind
            && string.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal)
            && Bytes == other.Bytes
            && Width == other.Width
            && Height == other.Height
            && Evidence == other.Evidence;
    }

    /// <summary>Retention: the files are deleted by the caller; this drops the location evidence.</summary>
    public void Purge(DateTimeOffset now)
    {
        PurgedAt ??= now;
        Latitude = null;
        Longitude = null;
        LocationAccuracyM = null;
        LocationSource = PhotoLocationSource.None;
    }

    public ErrorOr<Success> Remove(Guid memberId, DateTimeOffset now)
    {
        if (RemovedAt is not null)
        {
            return GarageErrors.Photo.NotFound;
        }

        RemovedAt = now;
        RemovedByMemberId = memberId;
        return Result.Success;
    }
}
