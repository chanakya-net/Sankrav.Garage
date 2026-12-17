using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Storage;

namespace Sankrav.Garage.Infrastructure.Storage;

/// <summary>
/// Private Azure Blob store for frozen document photo copies and rendered PDFs.
/// Shares the workshop storage container with job photos under the <c>documents/</c> prefix.
/// </summary>
public sealed class AzureBlobDocumentStore : IDocumentBlobStore, IDisposable
{
    private const string Sha256MetadataKey = AzureBlobPhotoStore.Sha256MetadataKey;
    private static readonly TimeSpan DelegationKeyLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan DelegationKeyRenewBefore = TimeSpan.FromMinutes(20);

    private readonly BlobServiceClient _service;
    private readonly BlobContainerClient _container;
    private readonly TimeProvider _time;
    private readonly bool _createContainer;
    private readonly Uri? _emulatorPublicEndpoint;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _containerReady;
    private UserDelegationKey? _delegationKey;

    public AzureBlobDocumentStore(IOptions<PhotoStorageOptions> options, TimeProvider time)
        : this(CreateServiceClient(ValueOf(options)), ValueOf(options), time)
    {
    }

    internal AzureBlobDocumentStore(BlobServiceClient service, PhotoStorageOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        _service = service;
        _container = service.GetBlobContainerClient(options.ContainerName);
        _time = time;
        _createContainer = options.UsesEmulator && options.CreateContainerIfNotExists;
        ReadLinkLifetime = TimeSpan.FromMinutes(options.ReadLinkMinutes);
        _emulatorPublicEndpoint = options.UsesEmulator && !string.IsNullOrWhiteSpace(options.EmulatorPublicBlobEndpoint)
            ? new Uri(options.EmulatorPublicBlobEndpoint.TrimEnd('/') + "/")
            : null;
    }

    public TimeSpan ReadLinkLifetime { get; }

    public Task<byte[]> DownloadBytesAsync(string key, CancellationToken cancellationToken) =>
        GuardAsync(
            async () =>
            {
                await EnsureContainerAsync(cancellationToken);
                var response = await _container.GetBlobClient(key).DownloadContentAsync(cancellationToken);
                return response.Value.Content.ToArray();
            },
            cancellationToken);

    public Task<byte[]?> TryDownloadBytesAsync(string key, CancellationToken cancellationToken) =>
        GuardAsync<byte[]?>(
            async () =>
            {
                await EnsureContainerAsync(cancellationToken);
                try
                {
                    var response = await _container.GetBlobClient(key).DownloadContentAsync(cancellationToken);
                    return response.Value.Content.ToArray();
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    return null;
                }
            },
            cancellationToken);

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) =>
        GuardAsync(
            async () =>
            {
                await EnsureContainerAsync(cancellationToken);
                var response = await _container.GetBlobClient(key).ExistsAsync(cancellationToken);
                return response.Value;
            },
            cancellationToken);

    public Task<BlobPutOutcome> PutIfAbsentAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string contentType,
        string sha256Hex,
        CancellationToken cancellationToken) =>
        GuardAsync(() => PutCoreAsync(key, content, contentType, sha256Hex, cancellationToken), cancellationToken);

    public Task<Uri> CreateReadLinkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) =>
        GuardAsync(() => CreateReadLinkCoreAsync(key, lifetime, cancellationToken), cancellationToken);

    public Task DeleteIfExistsAsync(string key, CancellationToken cancellationToken) =>
        GuardAsync(
            async () =>
            {
                await EnsureContainerAsync(cancellationToken);
                var response = await _container.GetBlobClient(key).DeleteIfExistsAsync(
                    DeleteSnapshotsOption.IncludeSnapshots,
                    cancellationToken: cancellationToken);
                return response.Value;
            },
            cancellationToken);

    public async IAsyncEnumerable<string> ListDocumentKeysCreatedBeforeAsync(
        DateTimeOffset createdBefore,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await GuardAsync(
            async () =>
            {
                await EnsureContainerAsync(cancellationToken);
                return true;
            },
            cancellationToken);
        await using var blobs = _container.GetBlobsAsync(
                traits: BlobTraits.None,
                states: BlobStates.None,
                prefix: DocumentBlobKeys.Prefix,
                cancellationToken: cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        while (await GuardAsync(async () => await blobs.MoveNextAsync(), cancellationToken))
        {
            var item = blobs.Current;
            if (item.Properties.CreatedOn is { } created && created < createdBefore)
            {
                yield return item.Name;
            }
        }
    }

    public void Dispose() => _gate.Dispose();

    private static async Task<T> GuardAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await work();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is RequestFailedException or AuthenticationFailedException
            or HttpRequestException or TimeoutException or OperationCanceledException or AggregateException)
        {
            throw new PhotoStorageUnavailableException("Document storage request failed.", ex);
        }
    }

    private async Task<BlobPutOutcome> PutCoreAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string contentType,
        string sha256Hex,
        CancellationToken cancellationToken)
    {
        await EnsureContainerAsync(cancellationToken);
        var blob = _container.GetBlobClient(key);
        var cacheControl = string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
            ? "private, no-store"
            : "private, max-age=300";
        var upload = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType, CacheControl = cacheControl },
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { [Sha256MetadataKey] = sha256Hex },
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
        };

        try
        {
            await blob.UploadAsync(BinaryData.FromBytes(content), upload, cancellationToken);
            return BlobPutOutcome.Created;
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            var properties = await blob.GetPropertiesAsync(cancellationToken: cancellationToken);
            var stored = properties.Value.Metadata.TryGetValue(Sha256MetadataKey, out var hash) ? hash : null;
            return string.Equals(stored, sha256Hex, StringComparison.Ordinal)
                ? BlobPutOutcome.AlreadyStoredSameContent
                : BlobPutOutcome.AlreadyStoredDifferentContent;
        }
    }

    private async Task<Uri> CreateReadLinkCoreAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(key);
        var now = _time.GetUtcNow();
        var sas = new BlobSasBuilder
        {
            BlobContainerName = _container.Name,
            BlobName = key,
            Resource = "b",
            StartsOn = now.AddMinutes(-1),
            ExpiresOn = now.Add(lifetime),
        };
        sas.SetPermissions(BlobSasPermissions.Read);

        if (blob.CanGenerateSasUri)
        {
            return ToPublicEmulatorUri(blob.GenerateSasUri(sas));
        }

        sas.Protocol = SasProtocol.Https;
        var delegationKey = await GetDelegationKeyAsync(now, cancellationToken);
        var query = sas.ToSasQueryParameters(delegationKey, _service.AccountName);
        return new UriBuilder(blob.Uri) { Query = query.ToString() }.Uri;
    }

    private async Task<UserDelegationKey> GetDelegationKeyAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var current = _delegationKey;
        if (current is not null && current.SignedExpiresOn - now > DelegationKeyRenewBefore)
        {
            return current;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            current = _delegationKey;
            if (current is not null && current.SignedExpiresOn - now > DelegationKeyRenewBefore)
            {
                return current;
            }

            var response = await _service.GetUserDelegationKeyAsync(
                new BlobGetUserDelegationKeyOptions(now.Add(DelegationKeyLifetime)) { StartsOn = now.AddMinutes(-1) },
                cancellationToken);
            _delegationKey = response.Value;
            return response.Value;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Uri ToPublicEmulatorUri(Uri sasUri)
    {
        if (_emulatorPublicEndpoint is null)
        {
            return sasUri;
        }

        var path = sasUri.AbsolutePath;
        var start = path.IndexOf('/' + _container.Name + '/', StringComparison.Ordinal) + 1;
        return new Uri(_emulatorPublicEndpoint, path[start..] + sasUri.Query);
    }

    private async Task EnsureContainerAsync(CancellationToken cancellationToken)
    {
        if (!_createContainer || _containerReady)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_containerReady)
            {
                await _container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
                _containerReady = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PhotoStorageOptions ValueOf(IOptions<PhotoStorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Value;
    }

    private static BlobServiceClient CreateServiceClient(PhotoStorageOptions options)
    {
        if (options.UsesEmulator)
        {
            return new BlobServiceClient(options.ConnectionString);
        }

        TokenCredential credential = string.IsNullOrWhiteSpace(options.ManagedIdentityClientId)
            ? new DefaultAzureCredential()
            : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(options.ManagedIdentityClientId));
        return new BlobServiceClient(new Uri(options.BlobServiceUri!), credential);
    }
}

public sealed class DisabledDocumentBlobStore : IDocumentBlobStore
{
    public TimeSpan ReadLinkLifetime => TimeSpan.FromMinutes(5);

    public Task<byte[]> DownloadBytesAsync(string key, CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();

    public Task<byte[]?> TryDownloadBytesAsync(string key, CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();

    public Task<BlobPutOutcome> PutIfAbsentAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string contentType,
        string sha256Hex,
        CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();

    public Task<Uri> CreateReadLinkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();

    public Task DeleteIfExistsAsync(string key, CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();

    public IAsyncEnumerable<string> ListDocumentKeysCreatedBeforeAsync(
        DateTimeOffset createdBefore,
        CancellationToken cancellationToken) =>
        AsyncEnumerable.Empty<string>();
}
