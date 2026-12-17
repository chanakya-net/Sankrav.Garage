using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Photos;

/// <summary>
/// When and where a photo was taken, as the phone reported it. The server's own upload time
/// is the time the system can vouch for; see <see cref="Entities.JobPhoto.UploadedAt"/>.
/// </summary>
public sealed record PhotoEvidence(
    DateTimeOffset TakenAt,
    PhotoTimeSource TakenAtSource,
    decimal? Latitude,
    decimal? Longitude,
    decimal? LocationAccuracyM,
    PhotoLocationSource LocationSource)
{
    public const decimal MaxAccuracyM = 100_000m;

    /// <summary>Photos taken before this are refused as a broken clock or a forged value.</summary>
    public static readonly DateTimeOffset EarliestTakenAt = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>A phone clock this far ahead of the server is flagged, not refused.</summary>
    public static readonly TimeSpan ClockSkewAllowance = TimeSpan.FromMinutes(5);

    public static ErrorOr<PhotoEvidence> Create(PhotoEvidence raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.TakenAt < EarliestTakenAt || !Enum.IsDefined(raw.TakenAtSource) || !Enum.IsDefined(raw.LocationSource))
        {
            return GarageErrors.Photo.InvalidEvidence;
        }

        // Stored as an instant (timestamptz holds UTC only); the phone shows it in the workshop's time zone.
        // Whole milliseconds, as phones send them, so a replay compares equal after the database round trip.
        var utc = raw.TakenAt.ToUniversalTime();
        raw = raw with { TakenAt = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMillisecond)) };
        var hasCoordinates = raw.Latitude.HasValue || raw.Longitude.HasValue;
        if (raw.LocationSource == PhotoLocationSource.None)
        {
            return hasCoordinates || raw.LocationAccuracyM.HasValue
                ? GarageErrors.Photo.InvalidEvidence
                : raw;
        }

        if (raw.Latitude is not { } lat || raw.Longitude is not { } lon
            || lat is < -90m or > 90m || lon is < -180m or > 180m
            || raw.LocationAccuracyM is < 0m or > MaxAccuracyM)
        {
            return GarageErrors.Photo.InvalidEvidence;
        }

        // About 10 cm. More digits are noise and would make a replay look different.
        return raw with
        {
            Latitude = Math.Round(lat, 6, MidpointRounding.ToEven),
            Longitude = Math.Round(lon, 6, MidpointRounding.ToEven),
            LocationAccuracyM = raw.LocationAccuracyM is { } accuracy ? Math.Round(accuracy, 1, MidpointRounding.ToEven) : null,
        };
    }
}

/// <summary>The stored file, as checked by the server.</summary>
public sealed record PhotoFile(string ContentHash, int Bytes, int Width, int Height, int PreviewBytes);

public sealed record PhotoDetails(PhotoKind Kind, PhotoFile File, PhotoEvidence Evidence);
