using System.Globalization;
using Sankrav.Garage.Application.Abstractions.Storage;

namespace Sankrav.Garage.Application.Abstractions.Documents;

/// <summary>
/// Private storage for frozen document photo copies and rendered PDFs.
/// Uses keys under the <c>documents/</c> prefix so photo orphan cleanup and photo retention never touch them.
/// </summary>
public interface IDocumentBlobStore
{
    TimeSpan ReadLinkLifetime { get; }

    Task<byte[]> DownloadBytesAsync(string key, CancellationToken cancellationToken);

    Task<byte[]?> TryDownloadBytesAsync(string key, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string key, CancellationToken cancellationToken);

    Task<BlobPutOutcome> PutIfAbsentAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string contentType,
        string sha256Hex,
        CancellationToken cancellationToken);

    Task<Uri> CreateReadLinkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken);

    Task DeleteIfExistsAsync(string key, CancellationToken cancellationToken);

    IAsyncEnumerable<string> ListDocumentKeysCreatedBeforeAsync(
        DateTimeOffset createdBefore,
        CancellationToken cancellationToken);
}

public static class DocumentBlobKeys
{
    public const string Prefix = "documents/";

    public static string Photo(Guid workshopId, Guid jobId, Guid documentId, Guid sourcePhotoId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{Prefix}{workshopId:D}/{jobId:D}/{documentId:D}/photos/{sourcePhotoId:D}");

    public static string Pdf(Guid workshopId, Guid jobId, Guid documentId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{Prefix}{workshopId:D}/{jobId:D}/{documentId:D}/document.pdf");

    public static bool TryParse(string key, out Guid workshopId, out Guid documentId)
    {
        workshopId = Guid.Empty;
        documentId = Guid.Empty;
        if (string.IsNullOrEmpty(key) || !key.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = key[Prefix.Length..].Split('/');
        return parts.Length >= 4
            && Guid.TryParse(parts[0], out workshopId)
            && Guid.TryParse(parts[1], out _)
            && Guid.TryParse(parts[2], out documentId);
    }
}
