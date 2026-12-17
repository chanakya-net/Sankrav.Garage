using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Storage;

namespace Sankrav.Garage.Infrastructure.Storage;

/// <summary>
/// Photos in a private Azure Blob container. In Azure the API signs in with its managed identity and
/// signs viewing links with a user delegation key; against Azurite it uses the emulator's well-known key.
/// </summary>
public sealed class AzureBlobPhotoStore : IPhotoBlobStore, IDisposable
{
    internal const string Sha256MetadataKey = "sha256";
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

    public AzureBlobPhotoStore(IOptions<PhotoStorageOptions> options, TimeProvider time)
        : this(CreateServiceClient(ValueOf(options)), ValueOf(options), time)
    {
    }

    internal AzureBlobPhotoStore(BlobServiceClient service, PhotoStorageOptions options, TimeProvider time)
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

    public Task<BlobPutOutcome> PutIfAbsentAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string sha256Hex,
        CancellationToken cancellationToken) =>
        GuardAsync(() => PutCoreAsync(key, content, sha256Hex, cancellationToken), cancellationToken);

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

    public async IAsyncEnumerable<string> ListKeysCreatedBeforeAsync(
        DateTimeOffset createdBefore,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The cleanup and retention workers call this; an untranslated SDK failure would end the API host.
        await GuardAsync(
            async () =>
            {
                await EnsureContainerAsync(cancellationToken);
                return true;
            },
            cancellationToken);
        await using var blobs = _container.GetBlobsAsync(cancellationToken: cancellationToken)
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

    public Task<Uri> CreateReadLinkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) =>
        GuardAsync(() => CreateReadLinkCoreAsync(key, lifetime, cancellationToken), cancellationToken);

    public void Dispose() => _gate.Dispose();

    /// <summary>Every storage failure becomes one exception the upload maps to 503; cancellation passes through.</summary>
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
            throw new PhotoStorageUnavailableException("Photo storage request failed.", ex);
        }
    }

    private async Task<BlobPutOutcome> PutCoreAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string sha256Hex,
        CancellationToken cancellationToken)
    {
        await EnsureContainerAsync(cancellationToken);
        var blob = _container.GetBlobClient(key);
        var upload = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "image/jpeg", CacheControl = "private, max-age=300" },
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
            // Azurite only: options validation refuses a shared-key connection string for any real account.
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

/// <summary>Used only in Development and Testing when no storage is configured.</summary>
public sealed class DisabledPhotoBlobStore : IPhotoBlobStore
{
    public TimeSpan ReadLinkLifetime => TimeSpan.FromMinutes(5);

    public Task<BlobPutOutcome> PutIfAbsentAsync(
        string key,
        ReadOnlyMemory<byte> content,
        string sha256Hex,
        CancellationToken cancellationToken) => throw new PhotoStorageUnavailableException();

    public Task DeleteIfExistsAsync(string key, CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();

    public IAsyncEnumerable<string> ListKeysCreatedBeforeAsync(DateTimeOffset createdBefore, CancellationToken cancellationToken) =>
        AsyncEnumerable.Empty<string>();

    public Task<Uri> CreateReadLinkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) =>
        throw new PhotoStorageUnavailableException();
}
