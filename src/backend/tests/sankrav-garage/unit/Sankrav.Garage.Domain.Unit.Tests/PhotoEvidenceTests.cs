using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Photos;

namespace Sankrav.Garage.Domain.Unit.Tests;

public sealed class PhotoEvidenceTests
{
    private const PhotoLocationSource NoLocation = PhotoLocationSource.None;
    private const PhotoLocationSource Device = PhotoLocationSource.Device;
    private static readonly DateTimeOffset Taken = new(2026, 12, 17, 9, 30, 15, 123, TimeSpan.FromHours(5.5));

    [Fact]
    public void Location_IsRoundedToSixPlaces_AndTimeIsStoredAsUtcToTheMillisecond()
    {
        var evidence = Make(18.5204301234m, 73.8567429876m, 12.34m, Device, Taken.AddTicks(4567)).Value;
        var location = (evidence.Latitude!.Value, evidence.Longitude!.Value, evidence.LocationAccuracyM!.Value);
        Assert.Equal((18.520430m, 73.856743m, 12.3m), location);
        Assert.Equal(TimeSpan.Zero, evidence.TakenAt.Offset);
        Assert.Equal(Taken, evidence.TakenAt);
    }

    [Fact]
    public void NoLocation_MustCarryNoCoordinates()
    {
        Assert.False(Make(null, null, null, NoLocation).IsError);
        Assert.True(Make(1m, 1m, null, NoLocation).IsError);
        Assert.True(Make(null, null, 5m, NoLocation).IsError);
    }

    [Theory]
    [InlineData(91, 0, 5)]
    [InlineData(-91, 0, 5)]
    [InlineData(0, 181, 5)]
    [InlineData(0, -181, 5)]
    [InlineData(0, 0, -1)]
    [InlineData(0, 0, 100001)]
    public void OutOfRangeLocations_AreRefused(double lat, double lon, double accuracy)
    {
        var result = Make((decimal)lat, (decimal)lon, (decimal)accuracy, PhotoLocationSource.File);
        Assert.Equal("Photo.InvalidEvidence", result.FirstError.Code);
    }

    [Fact]
    public void HalfALocation_AnAncientTime_OrUnknownSources_AreRefused()
    {
        Assert.True(Make(1m, null, null, Device).IsError);
        Assert.True(Make(null, null, null, NoLocation, new DateTimeOffset(2019, 12, 31, 0, 0, 0, TimeSpan.Zero)).IsError);
        Assert.True(PhotoEvidence.Create(new PhotoEvidence(Taken, (PhotoTimeSource)9, null, null, null, NoLocation)).IsError);
        Assert.True(Make(null, null, null, (PhotoLocationSource)9).IsError);
    }

    private static ErrorOr<PhotoEvidence> Make(
        decimal? lat,
        decimal? lon,
        decimal? accuracy,
        PhotoLocationSource source,
        DateTimeOffset? takenAt = null) =>
        PhotoEvidence.Create(new PhotoEvidence(takenAt ?? Taken, PhotoTimeSource.File, lat, lon, accuracy, source));
}
