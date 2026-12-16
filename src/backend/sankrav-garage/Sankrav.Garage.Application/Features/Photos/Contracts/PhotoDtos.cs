using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Photos.Contracts;

public sealed record JobPhotoDto(
    Guid Id,
    Guid JobId,
    PhotoKind Kind,
    int Width,
    int Height,
    int Bytes,
    DateTimeOffset TakenAt,
    PhotoTimeSource TakenAtSource,
    decimal? Latitude,
    decimal? Longitude,
    decimal? LocationAccuracyM,
    PhotoLocationSource LocationSource,
    DateTimeOffset UploadedAt,
    bool PhoneClockLooksWrong,
    Guid MemberId,
    string TakenByName,
    Uri ViewUrl,
    Uri PreviewUrl,
    DateTimeOffset LinksExpireAt);

public sealed record PhotoUploadResult(JobPhotoDto Photo, bool Replayed);

public sealed record PhotoEvidenceDto(
    DateTimeOffset TakenAt,
    PhotoTimeSource TakenAtSource,
    decimal? Latitude,
    decimal? Longitude,
    decimal? LocationAccuracyM,
    PhotoLocationSource LocationSource);

/// <summary>The bytes as received. The hash is the one the phone declared.</summary>
public sealed record UploadedPhotoFiles(ReadOnlyMemory<byte> Photo, string DeclaredSha256, ReadOnlyMemory<byte> Preview);
