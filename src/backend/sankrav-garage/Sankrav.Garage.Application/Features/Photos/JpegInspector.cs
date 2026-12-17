using ErrorOr;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Photos;

/// <summary>
/// Checks that bytes are a baseline or progressive JPEG and reads its size, without decoding any pixels.
/// Refuses EXIF and XMP (APP1) and IPTC (APP13) blocks, so a stored photo carries no hidden metadata.
/// </summary>
public static class JpegInspector
{
    private const byte Marker = 0xFF;
    private const byte StartOfImage = 0xD8;
    private const byte EndOfImage = 0xD9;
    private const byte StartOfScan = 0xDA;
    private const byte App1 = 0xE1;
    private const byte App13 = 0xED;

    public static ErrorOr<JpegSize> Inspect(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != Marker || data[1] != StartOfImage
            || data[^2] != Marker || data[^1] != EndOfImage)
        {
            return GarageErrors.Photo.InvalidFile;
        }

        JpegSize? size = null;
        var pos = 2;
        while (true)
        {
            var segment = ReadSegment(data, ref pos);
            if (segment is null)
            {
                return GarageErrors.Photo.InvalidFile;
            }

            var (marker, body) = segment.Value;
            if (marker is App1 or App13)
            {
                return GarageErrors.Photo.MetadataPresent;
            }

            if (marker == StartOfScan)
            {
                return size is { } found ? found : GarageErrors.Photo.InvalidFile;
            }

            if (IsStartOfFrame(marker))
            {
                size = ReadFrameSize(data.Slice(body.Start, body.Length));
                if (size is null)
                {
                    return GarageErrors.Photo.InvalidFile;
                }
            }
        }
    }

    /// <summary>Reads one marker segment header. Returns null when the structure is broken.</summary>
    private static (byte Marker, (int Start, int Length) Body)? ReadSegment(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos >= data.Length || data[pos] != Marker)
        {
            return null;
        }

        while (pos < data.Length && data[pos] == Marker)
        {
            pos++;
        }

        if (pos + 2 >= data.Length)
        {
            return null;
        }

        var marker = data[pos];
        if (marker is 0x00 or StartOfImage or EndOfImage || marker is >= 0xD0 and <= 0xD7)
        {
            return null;
        }

        var length = (data[pos + 1] << 8) | data[pos + 2];
        var bodyStart = pos + 3;
        var bodyLength = length - 2;
        if (length < 2 || bodyStart + bodyLength > data.Length)
        {
            return null;
        }

        pos = bodyStart + bodyLength;
        return (marker, (bodyStart, bodyLength));
    }

    // SOF0–SOF15 except DHT (C4), JPG (C8) and DAC (CC).
    private static bool IsStartOfFrame(byte marker) =>
        marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;

    private static JpegSize? ReadFrameSize(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 5)
        {
            return null;
        }

        var height = (frame[1] << 8) | frame[2];
        var width = (frame[3] << 8) | frame[4];
        return width > 0 && height > 0 ? new JpegSize(width, height) : null;
    }
}

public readonly record struct JpegSize(int Width, int Height)
{
    public int LongSide => Math.Max(Width, Height);
}
