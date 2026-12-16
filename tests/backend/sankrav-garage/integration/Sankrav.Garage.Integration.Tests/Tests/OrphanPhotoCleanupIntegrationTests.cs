using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Photos.Abstractions;
using Sankrav.Garage.Application.Features.Photos.Contracts;
using Sankrav.Garage.Infrastructure.Storage;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class OrphanPhotoCleanupIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task Cleanup_DeletesOnlyDayOldFilesThatNeverGotARow()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@orphans.in", "Tidy Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 OR 0001");
        var savedId = Guid.NewGuid();
        var put = await PhotoUploads.PutAsync(owner.Client, $"/api/jobs/{job.Id}/photos/{savedId}", PhotoUploads.Jpeg(800, 600, 1));
        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        var saved = await GarageActors.ReadAsync<JobPhotoDto>(put);

        var store = factory.Services.GetRequiredService<IPhotoBlobStore>();
        var orphanId = Guid.NewGuid();
        var orphanKey = PhotoBlobKeys.Photo(owner.Workshop.Id, job.Id, orphanId);
        var orphanPreview = PhotoBlobKeys.Preview(owner.Workshop.Id, job.Id, orphanId);
        var ct = TestContext.Current.CancellationToken;
        byte[] bytes = [1, 2, 3];
        await store.PutIfAbsentAsync(orphanKey, bytes, PhotoUploads.Sha(bytes), ct);
        await store.PutIfAbsentAsync(orphanPreview, bytes, PhotoUploads.Sha(bytes), ct);
        var scopes = factory.Services.GetRequiredService<IServiceScopeFactory>();

        var today = new OrphanPhotoCleanup(scopes, store, TimeProvider.System, NullLogger<OrphanPhotoCleanup>.Instance);
        Assert.Equal(0, await today.RunOnceAsync(ct));

        var later = new MutableTimeProvider(DateTimeOffset.UtcNow.AddDays(2));
        var twoDaysOn = new OrphanPhotoCleanup(scopes, store, later, NullLogger<OrphanPhotoCleanup>.Instance);
        Assert.Equal(2, await twoDaysOn.RunOnceAsync(ct));
        Assert.Equal(0, await twoDaysOn.RunOnceAsync(ct));

        using var browser = new HttpClient();
        var orphanLink = await store.CreateReadLinkAsync(orphanKey, TimeSpan.FromMinutes(5), ct);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(orphanLink, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(saved.ViewUrl, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(saved.PreviewUrl, ct)).StatusCode);
    }

    /// <summary>Retention purges the row before deleting files; a file it failed to delete is cleaned here.</summary>
    [Fact]
    public async Task Cleanup_DeletesFilesLeftBehindByAPurgedRow()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@purged.in", "Purge Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 PU 0001");
        var photoId = Guid.NewGuid();
        var put = await PhotoUploads.PutAsync(owner.Client, $"/api/jobs/{job.Id}/photos/{photoId}", PhotoUploads.Jpeg(800, 600, 1));
        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        var saved = await GarageActors.ReadAsync<JobPhotoDto>(put);
        var ct = TestContext.Current.CancellationToken;
        var scopes = factory.Services.GetRequiredService<IServiceScopeFactory>();
        await using (var scope = scopes.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPhotoPersistence>()
                .MarkPurgedAsync(owner.Workshop.Id, [photoId], DateTimeOffset.UtcNow, ct);
        }

        var store = factory.Services.GetRequiredService<IPhotoBlobStore>();
        var later = new MutableTimeProvider(DateTimeOffset.UtcNow.AddDays(2));
        var cleanup = new OrphanPhotoCleanup(scopes, store, later, NullLogger<OrphanPhotoCleanup>.Instance);
        Assert.Equal(2, await cleanup.RunOnceAsync(ct));

        using var browser = new HttpClient();
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(saved.ViewUrl, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(saved.PreviewUrl, ct)).StatusCode);
    }
}
