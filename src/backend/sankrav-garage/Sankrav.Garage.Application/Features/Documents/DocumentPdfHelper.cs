using System.Security.Cryptography;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Documents;

/// <summary>
/// Shared helper that renders a frozen document version to PDF and stores it once under its immutable key.
/// Always reads from frozen <see cref="DocumentVersion"/> content and <see cref="DocumentPhoto"/> copies.
/// </summary>
public static class DocumentPdfHelper
{
    public const string PdfContentType = "application/pdf";

    public static async Task<byte[]> RenderAndStoreAsync(
        LoadedDocumentForPdf loaded,
        IDocumentBlobStore blobStore,
        IDocumentRenderer renderer,
        IReadOnlyDictionary<Guid, byte[]>? cachedPhotoBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(blobStore);
        ArgumentNullException.ThrowIfNull(renderer);

        var photoAssets = await LoadPhotoAssetsAsync(loaded.Content, loaded.Photos, blobStore, cachedPhotoBytes, cancellationToken);
        var model = new DocumentRenderModel(
            loaded.Version.Id,
            loaded.Version.Kind,
            loaded.Version.Version,
            loaded.Version.SchemaVersion,
            loaded.Version.Language,
            loaded.Version.CreatedAt,
            loaded.Content);

        var pdfBytes = renderer.RenderPdf(model, photoAssets);
        var sha256Hex = Convert.ToHexStringLower(SHA256.HashData(pdfBytes));
        var pdfKey = DocumentBlobKeys.Pdf(loaded.Version.WorkshopId, loaded.Version.JobId, loaded.Version.Id);
        await blobStore.PutIfAbsentAsync(pdfKey, pdfBytes, PdfContentType, sha256Hex, cancellationToken);
        return pdfBytes;
    }

    public static string BuildFileName(DocumentVersion version, FrozenDocumentContent content)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(content);
        var safeJob = string.Concat(content.JobNumber.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'));
        if (string.IsNullOrEmpty(safeJob))
        {
            safeJob = "job";
        }

        var prefix = version.Kind switch
        {
            DocumentKind.Estimate => "estimate",
            DocumentKind.Completion => "completion-summary",
            _ => "intake-receipt",
        };
        return $"{prefix}-{safeJob}-v{version.Version}.pdf";
    }

    private static async Task<List<DocumentPhotoAsset>> LoadPhotoAssetsAsync(
        FrozenDocumentContent content,
        IReadOnlyList<DocumentPhoto> storedPhotos,
        IDocumentBlobStore blobStore,
        IReadOnlyDictionary<Guid, byte[]>? cachedPhotoBytes,
        CancellationToken cancellationToken)
    {
        var snapshotsById = content.Photos.ToDictionary(p => p.SourcePhotoId);
        var assets = new List<DocumentPhotoAsset>(storedPhotos.Count);
        foreach (var photo in storedPhotos.OrderBy(p => p.SortOrder))
        {
            if (!snapshotsById.TryGetValue(photo.SourcePhotoId, out var snapshot))
            {
                continue;
            }

            var bytes = cachedPhotoBytes is not null && cachedPhotoBytes.TryGetValue(photo.SourcePhotoId, out var cached)
                ? cached
                : await blobStore.DownloadBytesAsync(photo.BlobPath, cancellationToken);
            assets.Add(new DocumentPhotoAsset(snapshot.SourcePhotoId, snapshot.Kind, snapshot.TakenAt, bytes));
        }

        return assets;
    }
}
