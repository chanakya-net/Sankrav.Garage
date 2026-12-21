using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Photos;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class JpegInspectorTests
{
    private static readonly byte[] App0 = [0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0];
    private static readonly byte[] Scan = [0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00, 0x12, 0x34];

    [Theory]
    [InlineData(0xC0, 2560, 1920)]
    [InlineData(0xC2, 1920, 2560)]
    public void Reads_TheFrameSize_OfBaselineAndProgressiveJpegs(byte sof, int width, int height)
    {
        var info = JpegInspector.Inspect(Build(App0, Frame(sof, width, height), Scan, [0xFF, 0xD9]));
        Assert.False(info.IsError);
        Assert.Equal((width, height), (info.Value.Width, info.Value.Height));
        Assert.Equal(Math.Max(width, height), info.Value.LongSide);
    }

    [Fact]
    public void AcceptsFillBytes_AndAnIccProfile_ButRefusesExifXmpAndIptc()
    {
        byte[] icc = [0xFF, 0xE2, 0x00, 0x04, 0x00, 0x00];
        Assert.False(JpegInspector.Inspect(Build([0xFF], App0, icc, Frame(0xC0, 10, 10), Scan, [0xFF, 0xD9])).IsError);

        byte[] exif = [0xFF, 0xE1, 0x00, 0x04, 0x45, 0x78];
        byte[] iptc = [0xFF, 0xED, 0x00, 0x04, 0x50, 0x68];
        foreach (var block in new[] { exif, iptc })
        {
            var result = JpegInspector.Inspect(Build(App0, block, Frame(0xC0, 10, 10), Scan, [0xFF, 0xD9]));
            Assert.Equal("Photo.MetadataPresent", result.FirstError.Code);
        }
    }

    [Fact]
    public void Refuses_BrokenStructures()
    {
        byte[] eoi = [0xFF, 0xD9];
        var cases = new[]
        {
            Array.Empty<byte>(),
            "GIF89a not a jpeg"u8.ToArray(),
            Build(App0, Frame(0xC0, 10, 10), Scan),
            Build(App0, Scan, eoi),
            Build(App0, Frame(0xC0, 0, 10), Scan, eoi),
            Build(App0, [0xFF, 0xC0, 0x00, 0x40, 0x08], eoi),
            Build([0x00, 0x00], Scan, eoi),
            Build([0xFF, 0xD8], eoi),
        };

        Assert.All(cases, bytes => Assert.Equal("Photo.InvalidFile", JpegInspector.Inspect(bytes).FirstError.Code));
    }

    [Fact]
    public void BlobKeys_RoundTrip_ForPhotosAndPreviews_AndRejectOtherNames()
    {
        var (w, j, p) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.True(PhotoBlobKeys.TryParse(PhotoBlobKeys.Photo(w, j, p), out var w1, out var p1));
        Assert.Equal((w, p), (w1, p1));
        Assert.True(PhotoBlobKeys.TryParse(PhotoBlobKeys.Preview(w, j, p), out _, out var p2));
        Assert.Equal(p, p2);
        Assert.False(PhotoBlobKeys.TryParse("exports/report.pdf", out _, out _));
        Assert.False(PhotoBlobKeys.TryParse($"{w}/{j}/not-a-guid", out _, out _));
    }

    private static byte[] Frame(byte sof, int width, int height) =>
        [0xFF, sof, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00];

    private static byte[] Build(params byte[][] parts) => [0xFF, 0xD8, .. parts.SelectMany(p => p)];
}
