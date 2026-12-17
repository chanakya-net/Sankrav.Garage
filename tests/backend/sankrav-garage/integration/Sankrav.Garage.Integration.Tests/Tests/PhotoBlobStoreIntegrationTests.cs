using System.Net;
using System.Security.Cryptography;
using Azure.Storage.Blobs;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Infrastructure.Storage;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class PhotoBlobStoreIntegrationTests(SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task PutIfAbsent_StoresOnce_ConfirmsTheSameFile_AndRefusesDifferentContent()
    {
        using var store = CreateStore(out _);
        var key = PhotoBlobKeys.Photo(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        byte[] first = [1, 2, 3, 4];
        byte[] other = [9, 9, 9];
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(BlobPutOutcome.Created, await store.PutIfAbsentAsync(key, first, Sha(first), ct));
        Assert.Equal(BlobPutOutcome.AlreadyStoredSameContent, await store.PutIfAbsentAsync(key, first, Sha(first), ct));
        Assert.Equal(BlobPutOutcome.AlreadyStoredDifferentContent, await store.PutIfAbsentAsync(key, other, Sha(other), ct));
    }

    [Fact]
    public async Task RacingWritesOfOneKey_LeaveExactlyOneCreatedAndTheFirstFile()
    {
        using var store = CreateStore(out var container);
        var key = PhotoBlobKeys.Photo(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var ct = TestContext.Current.CancellationToken;
        byte[] content = [7, 7, 7, 7, 7];

        await store.PutIfAbsentAsync(PhotoBlobKeys.Photo(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), content, Sha(content), ct);
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => store.PutIfAbsentAsync(key, content, Sha(content), ct)));

        Assert.Single(outcomes, o => o == BlobPutOutcome.Created);
        Assert.All(outcomes, o => Assert.NotEqual(BlobPutOutcome.AlreadyStoredDifferentContent, o));
        var stored = await container.GetBlobClient(key).DownloadContentAsync(ct);
        Assert.Equal(content, stored.Value.Content.ToArray());
        Assert.Equal("image/jpeg", stored.Value.Details.ContentType);
    }

    [Fact]
    public async Task ReadLink_ReadsTheFile_UntilItExpires_AndTheContainerIsPrivate()
    {
        using var store = CreateStore(out var container);
        var key = PhotoBlobKeys.Photo(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xD9];
        var ct = TestContext.Current.CancellationToken;
        await store.PutIfAbsentAsync(key, content, Sha(content), ct);
        using var http = new HttpClient();

        var link = await store.CreateReadLinkAsync(key, TimeSpan.FromMinutes(5), ct);
        Assert.Equal(content, await http.GetByteArrayAsync(link, ct));

        var expired = await store.CreateReadLinkAsync(key, TimeSpan.FromMinutes(-2), ct);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(expired, ct)).StatusCode);

        var anonymous = container.GetBlobClient(key).Uri;
        Assert.NotEqual(HttpStatusCode.OK, (await http.GetAsync(anonymous, ct)).StatusCode);

        await store.DeleteIfExistsAsync(key, ct);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(link, ct)).StatusCode);
    }

    [Fact]
    public async Task EmulatorPublicEndpoint_RewritesOnlyTheHostOfViewingLinks()
    {
        var options = Options("http://localhost:10010/devstoreaccount1");
        using var store = new AzureBlobPhotoStore(new BlobServiceClient(options.ConnectionString), options, TimeProvider.System);
        var key = PhotoBlobKeys.Photo(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var link = await store.CreateReadLinkAsync(key, TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);

        Assert.Equal("localhost", link.Host);
        Assert.Equal(10010, link.Port);
        Assert.Equal($"/devstoreaccount1/{options.ContainerName}/{key}", link.AbsolutePath);
        Assert.Contains("sig=", link.Query, StringComparison.Ordinal);
        Assert.Contains("sp=r", link.Query, StringComparison.Ordinal);
    }

    private AzureBlobPhotoStore CreateStore(out BlobContainerClient container)
    {
        var options = Options(publicEndpoint: null);
        var service = new BlobServiceClient(options.ConnectionString);
        container = service.GetBlobContainerClient(options.ContainerName);
        return new AzureBlobPhotoStore(service, options, TimeProvider.System);
    }

    private PhotoStorageOptions Options(string? publicEndpoint) => new()
    {
        Provider = PhotoStorageOptions.AzureBlobProvider,
        ConnectionString = azurite.ConnectionString,
        CreateContainerIfNotExists = true,
        ContainerName = SharedAzuriteFixture.NewContainerName(),
        EmulatorPublicBlobEndpoint = publicEndpoint,
    };

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
