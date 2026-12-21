using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Photos.Abstractions;
using Sankrav.Garage.Application.Features.Photos.Contracts;
using Sankrav.Garage.Infrastructure.Storage;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class PhotoRetentionIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task StorageIsMeasuredPerWorkshop_AndRetentionDeletesOnlyClosedJobs_WhenSwitchedOn()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@retention.in", "Keep Motors");
        var other = await actors.CreateOwnerWithWorkshopAsync("Ravi", "ravi@retention.in", "Other Motors");
        var open = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 RT 0001");
        var closing = await GarageActors.OpenJobAsync(owner.Client, "Meera", "MH 12 RT 0002");
        var openPhoto = await UploadAsync(owner.Client, open.Id, 1);
        var closedPhoto = await UploadAsync(owner.Client, closing.Id, 2);
        await UploadAsync(other.Client, (await GarageActors.OpenJobAsync(other.Client, "Anu", "MH 12 RT 0003")).Id, 3);
        var cancel = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{closing.Id}/status",
            new { expectedRevision = closing.Revision, status = "Cancelled" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        var usage = await UsageAsync(factory, owner.Workshop.Id);
        Assert.Equal(2, usage.Photos);
        Assert.Equal(openPhoto.Bytes + closedPhoto.Bytes + PreviewBytes(2), usage.Bytes);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), usage.Since);

        var later = new MutableTimeProvider(DateTimeOffset.UtcNow.AddDays(3));
        Assert.Equal(0, await Retention(factory, later, enabled: false).RunOnceAsync(TestContext.Current.CancellationToken));
        var on = Retention(factory, later, enabled: true);
        Assert.Equal(1, await on.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await on.RunOnceAsync(TestContext.Current.CancellationToken));

        await AssertLinkAsync(closedPhoto.ViewUrl, HttpStatusCode.NotFound);
        await AssertLinkAsync(closedPhoto.PreviewUrl, HttpStatusCode.NotFound);
        await AssertLinkAsync(openPhoto.ViewUrl, HttpStatusCode.OK);
        Assert.Empty(await ListAsync(owner.Client, closing.Id));
        Assert.Single(await ListAsync(owner.Client, open.Id));

        var remaining = await UsageAsync(factory, owner.Workshop.Id);
        Assert.Equal(1, remaining.Photos);
        Assert.Equal(usage.Bytes - closedPhoto.Bytes - PreviewBytes(1), remaining.Bytes);
        Assert.Equal(1, (await UsageAsync(factory, other.Workshop.Id)).Photos);
    }

    private static async Task<PhotoStorageUsage> UsageAsync(GarageApiFactory factory, Guid workshopId)
    {
        await using var scope = factory.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var persistence = scope.ServiceProvider.GetRequiredService<IPhotoPersistence>();
        return await persistence.GetStorageUsageAsync(workshopId, TestContext.Current.CancellationToken);
    }

    private static async Task AssertLinkAsync(Uri link, HttpStatusCode expected)
    {
        using var browser = new HttpClient();
        Assert.Equal(expected, (await browser.GetAsync(link, TestContext.Current.CancellationToken)).StatusCode);
    }

    private static async Task<List<JobPhotoDto>> ListAsync(HttpClient client, Guid jobId) =>
        await GarageActors.ReadAsync<List<JobPhotoDto>>(
            await client.GetAsync($"/api/jobs/{jobId}/photos", TestContext.Current.CancellationToken));

    private static int PreviewBytes(int count) => count * PhotoUploads.Jpeg(480, 360, 99).Length;

    private static PhotoRetention Retention(GarageApiFactory factory, TimeProvider time, bool enabled) =>
        new(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<IPhotoBlobStore>(),
            Options.Create(new PhotoRetentionOptions { Enabled = enabled, KeepDaysAfterClose = 1 }),
            time,
            NullLogger<PhotoRetention>.Instance);

    private static async Task<JobPhotoDto> UploadAsync(HttpClient client, Guid jobId, int seed)
    {
        var response = await PhotoUploads.PutAsync(client, $"/api/jobs/{jobId}/photos/{Guid.NewGuid()}", PhotoUploads.Jpeg(800, 600, seed));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await GarageActors.ReadAsync<JobPhotoDto>(response);
    }
}
