using System.Security.Cryptography;
using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Photos.Abstractions;
using Sankrav.Garage.Application.Features.Photos.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Photos;

namespace Sankrav.Garage.Application.Features.Photos.Handlers;

public sealed record UploadJobPhotoCommand(
    Guid JobId,
    Guid PhotoId,
    PhotoKind Kind,
    UploadedPhotoFiles Files,
    PhotoEvidenceDto Evidence);

public sealed class UploadJobPhotoCommandValidator : AbstractValidator<UploadJobPhotoCommand>
{
    public UploadJobPhotoCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.PhotoId).NotEmpty();
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Files).NotNull();
        RuleFor(x => x.Evidence).NotNull();
    }
}

/// <summary>
/// Checks the file, then access and the ID in a short transaction, then stores the files with no
/// transaction open, then saves the row. A retry at any point replays or completes the first attempt.
/// </summary>
public sealed class UploadJobPhotoCommandHandler(
    IPhotoPersistence persistence,
    IPhotoBlobStore store,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<PhotoUploadResult>> Handle(UploadJobPhotoCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var details = PhotoFileChecks.Check(command.Kind, command.Files, command.Evidence);
        if (details.IsError)
        {
            return details.Errors;
        }

        var now = timeProvider.GetUtcNow();
        var check = await persistence.CheckUploadAsync(
            new PhotoUploadInput(scope.Value, command.JobId, command.PhotoId, details.Value, now),
            cancellationToken);
        if (check.IsError)
        {
            return check.Errors;
        }

        if (check.Value.Existing is { } existing)
        {
            return await ResultAsync(existing, replayed: true, now, cancellationToken);
        }

        var candidate = check.Value.Candidate!;
        var stored = await StoreFilesAsync(candidate, command.Files, cancellationToken);
        if (stored.IsError)
        {
            return stored.Errors;
        }

        var saved = await persistence.SaveAsync(scope.Value, candidate, cancellationToken);
        if (saved.IsError)
        {
            return saved.Errors;
        }

        return await ResultAsync(saved.Value.Photo, saved.Value.Replayed, now, cancellationToken);
    }

    /// <summary>
    /// Signing the viewing links can fail after the photo is saved. That is 503, not 500: the phone keeps the
    /// photo Waiting and its retry replays the saved photo.
    /// </summary>
    private async Task<ErrorOr<PhotoUploadResult>> ResultAsync(
        StoredPhoto photo,
        bool replayed,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            return new PhotoUploadResult(await PhotoDtoMapper.ToDtoAsync(photo, store, now, cancellationToken), replayed);
        }
        catch (PhotoStorageUnavailableException)
        {
            return GarageErrors.Photo.StorageUnavailable;
        }
    }

    private async Task<ErrorOr<Success>> StoreFilesAsync(
        JobPhoto photo,
        UploadedPhotoFiles files,
        CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await store.PutIfAbsentAsync(
                PhotoBlobKeys.Photo(photo.WorkshopId, photo.JobId, photo.Id),
                files.Photo,
                photo.ContentHash,
                cancellationToken);
            if (outcome == BlobPutOutcome.AlreadyStoredDifferentContent)
            {
                return GarageErrors.Photo.IdTaken;
            }

            // The preview follows the photo. A retry of the same photo keeps the preview stored first.
            await store.PutIfAbsentAsync(
                PhotoBlobKeys.Preview(photo.WorkshopId, photo.JobId, photo.Id),
                files.Preview,
                PhotoFileChecks.Sha256Hex(files.Preview.Span),
                cancellationToken);
            return Result.Success;
        }
        catch (PhotoStorageUnavailableException)
        {
            return GarageErrors.Photo.StorageUnavailable;
        }
    }
}

public sealed record ListJobPhotosQuery(Guid JobId);

public sealed class ListJobPhotosQueryHandler(
    IPhotoPersistence persistence,
    IPhotoBlobStore store,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<IReadOnlyList<JobPhotoDto>>> Handle(ListJobPhotosQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var photos = await persistence.ListAsync(scope.Value, query.JobId, cancellationToken);
        if (photos.IsError)
        {
            return photos.Errors;
        }

        var now = timeProvider.GetUtcNow();
        var result = new List<JobPhotoDto>(photos.Value.Count);
        try
        {
            foreach (var photo in photos.Value)
            {
                result.Add(await PhotoDtoMapper.ToDtoAsync(photo, store, now, cancellationToken));
            }
        }
        catch (PhotoStorageUnavailableException)
        {
            return GarageErrors.Photo.StorageUnavailable;
        }

        return result;
    }
}

public sealed record RemoveJobPhotoCommand(Guid JobId, Guid PhotoId);

public sealed class RemoveJobPhotoCommandHandler(
    IPhotoPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<Success>> Handle(RemoveJobPhotoCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.RemoveAsync(
            scope.Value,
            command.JobId,
            command.PhotoId,
            timeProvider.GetUtcNow(),
            cancellationToken);
    }
}

public static class PhotoDtoMapper
{
    public static async Task<JobPhotoDto> ToDtoAsync(
        StoredPhoto stored,
        IPhotoBlobStore store,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(store);
        var p = stored.Photo;
        var lifetime = store.ReadLinkLifetime;
        var view = await store.CreateReadLinkAsync(PhotoBlobKeys.Photo(p.WorkshopId, p.JobId, p.Id), lifetime, cancellationToken);
        var preview = await store.CreateReadLinkAsync(PhotoBlobKeys.Preview(p.WorkshopId, p.JobId, p.Id), lifetime, cancellationToken);
        return new JobPhotoDto(
            p.Id,
            p.JobId,
            p.Kind,
            p.Width,
            p.Height,
            p.Bytes,
            p.TakenAt,
            p.TakenAtSource,
            p.Latitude,
            p.Longitude,
            p.LocationAccuracyM,
            p.LocationSource,
            p.UploadedAt,
            p.PhoneClockLooksWrong,
            p.MemberId,
            stored.TakenByName,
            view,
            preview,
            now.Add(lifetime));
    }
}

public static class PhotoFileChecks
{
    public static ErrorOr<PhotoDetails> Check(PhotoKind kind, UploadedPhotoFiles files, PhotoEvidenceDto evidence)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(evidence);
        if (files.Photo.Length > JobPhoto.MaxBytes)
        {
            return GarageErrors.Photo.TooLarge;
        }

        // An empty or cut-off body (for example WebKit bug 319985) fails the hash and is sent again.
        var hash = Sha256Hex(files.Photo.Span);
        if (files.Photo.IsEmpty || !string.Equals(hash, files.DeclaredSha256?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return GarageErrors.Photo.BodyIncomplete;
        }

        var photo = JpegInspector.Inspect(files.Photo.Span);
        if (photo.IsError)
        {
            return photo.Errors;
        }

        if (photo.Value.LongSide > JobPhoto.MaxLongSide
            || files.Preview.Length is < 1 or > JobPhoto.MaxPreviewBytes)
        {
            return GarageErrors.Photo.InvalidFile;
        }

        var preview = JpegInspector.Inspect(files.Preview.Span);
        if (preview.IsError)
        {
            return preview.Errors;
        }

        if (preview.Value.LongSide > JobPhoto.MaxPreviewLongSide)
        {
            return GarageErrors.Photo.InvalidFile;
        }

        return new PhotoDetails(
            kind,
            new PhotoFile(hash, files.Photo.Length, photo.Value.Width, photo.Value.Height, files.Preview.Length),
            new PhotoEvidence(
                evidence.TakenAt,
                evidence.TakenAtSource,
                evidence.Latitude,
                evidence.Longitude,
                evidence.LocationAccuracyM,
                evidence.LocationSource));
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
