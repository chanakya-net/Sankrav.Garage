namespace Sankrav.Garage.Application.Abstractions.Storage;

/// <summary>
/// Private photo storage (Azure Blob Storage in Azure, Azurite locally and in tests).
/// Writes are create-only: a key is written once and never overwritten, so a retry or a racing
/// upload can only confirm the first file or be refused.
/// </summary>
public interface IPhotoBlobStore
{
    /// <summary>Stores the bytes under the key unless a file is already there.</summary>
    /// <param name="key">From <see cref="PhotoBlobKeys"/>.</param>
    /// <param name="content">The file bytes.</param>
    /// <param name="sha256Hex">Lowercase hex SHA-256 of the bytes, kept as blob metadata.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    Task<BlobPutOutcome> PutIfAbsentAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string sha256Hex,
        CancellationToken cancellationToken);

    Task DeleteIfExistsAsync(string key, CancellationToken cancellationToken);

    /// <summary>Keys of files created before <paramref name="createdBefore"/>, for the orphan cleanup.</summary>
    IAsyncEnumerable<string> ListKeysCreatedBeforeAsync(DateTimeOffset createdBefore, CancellationToken cancellationToken);

    /// <summary>How long viewing links work (PhotoStorage:ReadLinkMinutes).</summary>
    TimeSpan ReadLinkLifetime { get; }

    /// <summary>A read-only link to one file that stops working after <paramref name="lifetime"/>.</summary>
    Task<Uri> CreateReadLinkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken);
}

public enum BlobPutOutcome
{
    Created,
    AlreadyStoredSameContent,
    AlreadyStoredDifferentContent,
}

/// <summary>Thrown when photo storage is switched off or cannot be reached.</summary>
public sealed class PhotoStorageUnavailableException : Exception
{
    public PhotoStorageUnavailableException()
        : base("Photo storage is unavailable.")
    {
    }

    public PhotoStorageUnavailableException(string message)
        : base(message)
    {
    }

    public PhotoStorageUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class PhotoBlobKeys
{
    public static string Photo(Guid workshopId, Guid jobId, Guid photoId) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{workshopId:D}/{jobId:D}/{photoId:D}");

    public static string Preview(Guid workshopId, Guid jobId, Guid photoId) =>
        Photo(workshopId, jobId, photoId) + ".preview";

    /// <summary>Reads the workshop and photo IDs back from a photo or preview key.</summary>
    public static bool TryParse(string key, out Guid workshopId, out Guid photoId)
    {
        workshopId = Guid.Empty;
        photoId = Guid.Empty;
        var parts = (key ?? string.Empty).Split('/');
        if (parts.Length != 3)
        {
            return false;
        }

        var photoPart = parts[2].EndsWith(".preview", StringComparison.Ordinal) ? parts[2][..^".preview".Length] : parts[2];
        return Guid.TryParse(parts[0], out workshopId) && Guid.TryParse(parts[1], out _) && Guid.TryParse(photoPart, out photoId);
    }
}
