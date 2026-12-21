using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

/// <summary>Builds tiny structurally valid JPEGs and the multipart upload the phone sends.</summary>
public static class PhotoUploads
{
    /// <summary>Ten minutes ago in India time, at whole-second precision like a camera clock.</summary>
    public static readonly DateTimeOffset TakenAt = DateTimeOffset.FromUnixTimeSeconds(
        DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds()).ToOffset(TimeSpan.FromHours(5.5));

    public static byte[] Jpeg(int width, int height, int seed, bool withExif = false, int scanBytes = 64)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        bytes.AddRange([0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        if (withExif)
        {
            bytes.AddRange([0xFF, 0xE1, 0x00, 0x08, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0]);
        }

        bytes.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03]);
        bytes.AddRange([0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);
        bytes.AddRange([0xFF, 0xDA, 0x00, 0x0C, 0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00]);
        var random = new Random(seed);
        for (var i = 0; i < scanBytes; i++)
        {
            bytes.Add((byte)random.Next(0, 0xFE));
        }

        bytes.AddRange([0xFF, 0xD9]);
        return [.. bytes];
    }

    public static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Sends one upload the way the phone does and disposes the form.</summary>
    public static async Task<HttpResponseMessage> PutAsync(
        HttpClient client,
        string url,
        byte[] photo,
        string? sha = null,
        byte[]? preview = null,
        Action<Dictionary<string, string>>? change = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var form = Form(photo, sha, preview, change);
        return await client.PutAsync(url, form);
    }

    // The form owns and disposes every part added to it.
#pragma warning disable CA2000
    private static MultipartFormDataContent Form(
        byte[] photo,
        string? sha,
        byte[]? preview,
        Action<Dictionary<string, string>>? change)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha256"] = sha ?? Sha(photo),
            ["kind"] = nameof(PhotoKind.Damage),
            ["takenAt"] = TakenAt.ToString("O", CultureInfo.InvariantCulture),
            ["takenAtSource"] = nameof(PhotoTimeSource.Device),
            ["latitude"] = "18.520430",
            ["longitude"] = "73.856743",
            ["locationAccuracyM"] = "12.5",
            ["locationSource"] = nameof(PhotoLocationSource.Device),
        };
        change?.Invoke(fields);

        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        form.Add(File(photo), "photo", "photo.jpg");
        form.Add(File(preview ?? Jpeg(480, 360, 99)), "preview", "preview.jpg");
        return form;
    }
#pragma warning restore CA2000

    private static ByteArrayContent File(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return content;
    }
}
