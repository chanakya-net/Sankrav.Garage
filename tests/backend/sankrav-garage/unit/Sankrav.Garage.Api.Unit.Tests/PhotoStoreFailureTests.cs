using Azure.Storage;
using Azure.Storage.Blobs;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Infrastructure.Storage;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class PhotoStoreFailureTests
{
    /// <summary>
    /// The cleanup and retention workers list blobs at startup. An SDK exception escaping that listing would
    /// stop the API host, so every storage failure must arrive as the one exception the workers catch.
    /// </summary>
    [Fact]
    public async Task ListingWhileStorageIsDown_ThrowsTheStorageUnavailableException()
    {
        var unreachable = new BlobServiceClient(
            new Uri("http://127.0.0.1:9/devstoreaccount1"),
            new StorageSharedKeyCredential(PhotoStorageOptions.EmulatorAccountName, "a2V5"),
            new BlobClientOptions { Retry = { MaxRetries = 0, NetworkTimeout = TimeSpan.FromSeconds(5) } });
        var options = new PhotoStorageOptions { Provider = PhotoStorageOptions.AzureBlobProvider };
        using var store = new AzureBlobPhotoStore(unreachable, options, TimeProvider.System);

        await Assert.ThrowsAsync<PhotoStorageUnavailableException>(async () =>
        {
            await foreach (var _ in store.ListKeysCreatedBeforeAsync(DateTimeOffset.UtcNow, TestContext.Current.CancellationToken))
            {
            }
        });
    }
}
