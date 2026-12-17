using System.Net;
using System.Text.Json;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Photos.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class PhotoUploadIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task Upload_SavesOnce_ARetryReplays_AndTheSameIdWithOtherContentIsRefused()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@photo-once.in", "Photo Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 PH 0001");
        var photoId = Guid.NewGuid();
        var photo = PhotoUploads.Jpeg(1920, 2560, seed: 1);
        var preview = PhotoUploads.Jpeg(360, 480, seed: 2);
        var url = $"/api/jobs/{job.Id}/photos/{photoId}";

        var first = await PhotoUploads.PutAsync(owner.Client, url, photo, preview: preview);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var saved = await GarageActors.ReadAsync<JobPhotoDto>(first);
        Assert.Equal((1920, 2560, photo.Length), (saved.Width, saved.Height, saved.Bytes));
        Assert.Equal(PhotoKind.Damage, saved.Kind);
        Assert.Equal(PhotoUploads.TakenAt, saved.TakenAt);
        Assert.Equal((18.520430m, 73.856743m, 12.5m), (saved.Latitude!.Value, saved.Longitude!.Value, saved.LocationAccuracyM!.Value));
        Assert.Equal(PhotoLocationSource.Device, saved.LocationSource);
        Assert.Equal("Asha", saved.TakenByName);
        Assert.False(saved.PhoneClockLooksWrong);

        var retry = await PhotoUploads.PutAsync(owner.Client, url, photo, preview: preview);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(saved.Id, (await GarageActors.ReadAsync<JobPhotoDto>(retry)).Id);

        var other = PhotoUploads.Jpeg(1920, 2560, seed: 3);
        var conflict = await PhotoUploads.PutAsync(owner.Client, url, other);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("Photo.IdTaken", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var otherFields = await PhotoUploads.PutAsync(owner.Client, url, photo, change: f => f["kind"] = "Outside");
        Assert.Equal(HttpStatusCode.Conflict, otherFields.StatusCode);

        var list = await GarageActors.ReadAsync<List<JobPhotoDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/photos"));
        var listed = Assert.Single(list);
        using var browser = new HttpClient();
        Assert.Equal(photo, await browser.GetByteArrayAsync(listed.ViewUrl, TestContext.Current.CancellationToken));
        Assert.Equal(preview, await browser.GetByteArrayAsync(listed.PreviewUrl, TestContext.Current.CancellationToken));

        var history = await GarageActors.ReadAsync<List<JobEventDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/history"));
        Assert.Single(history, e => e.Kind == JobEventKind.PhotoAdded);
        AssertNoLinkWasLogged(factory, listed.ViewUrl);
        var detail = await GarageActors.ReadAsync<JobDetailDto>(await owner.Client.GetAsync($"/api/jobs/{job.Id}"));
        Assert.Equal(job.Revision, detail.Revision);
    }

    [Fact]
    public async Task FiveParallelUploadsOfOneId_SaveOnePhoto_AndOnlyOneAnswersCreated()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@photo-race.in", "Race Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 PH 0002");
        var url = $"/api/jobs/{job.Id}/photos/{Guid.NewGuid()}";
        var photo = PhotoUploads.Jpeg(1200, 1600, seed: 4);
        var preview = PhotoUploads.Jpeg(360, 480, seed: 5);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            using var phone = GarageApiFactory.WithBearer(factory.CreateClient(), owner.Session.AccessToken);
            return await PhotoUploads.PutAsync(phone, url, photo, preview: preview);
        })).ToArray();
        gate.SetResult();
        var responses = await Task.WhenAll(attempts);

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, r.StatusCode.ToString()));
        var list = await GarageActors.ReadAsync<List<JobPhotoDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/photos"));
        Assert.Single(list);
        var history = await GarageActors.ReadAsync<List<JobEventDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/history"));
        Assert.Single(history, e => e.Kind == JobEventKind.PhotoAdded);
    }

    [Fact]
    public async Task BadFiles_AreRefusedWithTheReasonThePhoneActsOn()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@photo-bad.in", "Strict Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 PH 0003");
        var good = PhotoUploads.Jpeg(1920, 2560, seed: 6);

        var client = owner.Client;
        var id = job.Id;
        var text = "this is not a photo, it is a text file renamed to .jpg"u8.ToArray();
        var exif = PhotoUploads.Jpeg(1920, 2560, seed: 7, withExif: true);
        var oversized = PhotoUploads.Jpeg(1920, 2560, seed: 8, scanBytes: (2 * 1024 * 1024) + 1);
        var tooWide = PhotoUploads.Jpeg(3000, 2000, seed: 9);
        var bigPreview = PhotoUploads.Jpeg(1080, 1440, seed: 10);
        var badRequest = HttpStatusCode.BadRequest;

        await AssertRefusedAsync(client, id, badRequest, "Photo.InvalidFile", text);
        await AssertRefusedAsync(client, id, badRequest, "Photo.MetadataPresent", exif);
        await AssertRefusedAsync(client, id, badRequest, "Photo.BodyIncomplete", good, sha: PhotoUploads.Sha([1, 2, 3]));
        await AssertRefusedAsync(client, id, badRequest, "Photo.BodyIncomplete", [], sha: PhotoUploads.Sha(good));
        await AssertRefusedAsync(client, id, HttpStatusCode.RequestEntityTooLarge, "Photo.TooLarge", oversized);
        await AssertRefusedAsync(client, id, badRequest, "Photo.InvalidFile", tooWide);
        await AssertRefusedAsync(client, id, badRequest, "Photo.InvalidFile", good, preview: bigPreview);
        await AssertRefusedAsync(client, id, badRequest, "Photo.InvalidEvidence", good, change: f => f["latitude"] = "95");
        await AssertRefusedAsync(client, id, badRequest, "Photo.InvalidEvidence", good, change: f => f["locationSource"] = "None");

        Assert.Empty(await GarageActors.ReadAsync<List<JobPhotoDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/photos")));
    }

    [Fact]
    public async Task NoLocation_IsSaved_AndAPhoneClockAheadOfTheServerIsFlagged()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@photo-loc.in", "Where Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 PH 0004");
        var ahead = DateTimeOffset.UtcNow.AddHours(3).ToString("O", System.Globalization.CultureInfo.InvariantCulture);

        var response = await PhotoUploads.PutAsync(
            owner.Client,
            $"/api/jobs/{job.Id}/photos/{Guid.NewGuid()}",
            PhotoUploads.Jpeg(800, 600, seed: 11),
            change: f =>
            {
                f.Remove("latitude");
                f.Remove("longitude");
                f.Remove("locationAccuracyM");
                f["locationSource"] = "None";
                f["takenAt"] = ahead;
                f["takenAtSource"] = "File";
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var saved = await GarageActors.ReadAsync<JobPhotoDto>(response);
        Assert.Equal(PhotoLocationSource.None, saved.LocationSource);
        Assert.Null(saved.Latitude);
        Assert.Equal(PhotoTimeSource.File, saved.TakenAtSource);
        Assert.True(saved.PhoneClockLooksWrong);
    }

    [Fact]
    public async Task OtherWorkshops_AndUnassignedMechanics_LearnNothing_AndOnlyAdvisersRemove()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@photo-iso.in", "Isolated Motors");
        var stranger = await actors.CreateOwnerWithWorkshopAsync("Vikram", "vikram@photo-iso.in", "Other Motors");
        var mechanic = await actors.AddStaffAsync(owner, "Mohan", "mohan@photo-iso.in", WorkshopRole.Mechanic);
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 PH 0005");
        var photoId = Guid.NewGuid();
        var url = $"/api/jobs/{job.Id}/photos/{photoId}";
        var first = await PhotoUploads.PutAsync(owner.Client, url, PhotoUploads.Jpeg(800, 600, 12));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        foreach (var outsider in new[] { stranger.Client, mechanic.Client })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/jobs/{job.Id}/photos")).StatusCode);
            var put = await PhotoUploads.PutAsync(outsider, $"/api/jobs/{job.Id}/photos/{Guid.NewGuid()}", PhotoUploads.Jpeg(800, 600, 13));
            Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mechanic.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync(url)).StatusCode);
        Assert.Empty(await GarageActors.ReadAsync<List<JobPhotoDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/photos")));
        var history = await GarageActors.ReadAsync<List<JobEventDto>>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/history"));
        var removal = Assert.Single(history, e => e.Kind == JobEventKind.PhotoRemoved);
        Assert.Equal(owner.MemberId, removal.MemberId);
    }

    [Fact]
    public async Task TheSixtyFirstPhoto_IsRefused_AndStorageDown_AnswersServiceUnavailable()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "asha@photo-cap.in", "Busy Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH 12 PH 0006");
        for (var i = 0; i < 60; i++)
        {
            var put = await PhotoUploads.PutAsync(
                owner.Client,
                $"/api/jobs/{job.Id}/photos/{Guid.NewGuid()}",
                PhotoUploads.Jpeg(64, 48, 100 + i, scanBytes: 8),
                preview: PhotoUploads.Jpeg(32, 24, 200 + i, scanBytes: 8));
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        }

        await AssertRefusedAsync(owner.Client, job.Id, HttpStatusCode.Conflict, "Photo.LimitReached", PhotoUploads.Jpeg(64, 48, 999));

        await using var offlineDb = await postgres.CloneDatabaseAsync();
        await using var offline = new GarageApiFactory(offlineDb);
        var lone = await new GarageActors(offline).CreateOwnerWithWorkshopAsync("Ravi", "ravi@photo-down.in", "Offline Motors");
        var loneJob = await GarageActors.OpenJobAsync(lone.Client, "Kiran", "MH 12 PH 0007");
        await AssertRefusedAsync(
            lone.Client, loneJob.Id, HttpStatusCode.ServiceUnavailable, "Photo.StorageUnavailable", PhotoUploads.Jpeg(64, 48, 1));
    }

    private static void AssertNoLinkWasLogged(GarageApiFactory factory, Uri link)
    {
        var signature = link.Query.Split('&').Single(p => p.StartsWith("sig=", StringComparison.Ordinal))[4..];
        var logged = factory.LogSink.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain(logged, line => line.Contains(signature, StringComparison.Ordinal));
    }

    private static Task AssertRefusedAsync(
        HttpClient client,
        Guid jobId,
        HttpStatusCode status,
        string code,
        byte[] photo,
        string? sha = null) => AssertRefusedAsync(client, jobId, (status, code), photo, new Extras(sha, null, null));

    private static Task AssertRefusedAsync(
        HttpClient client,
        Guid jobId,
        HttpStatusCode status,
        string code,
        byte[] photo,
        byte[]? preview) => AssertRefusedAsync(client, jobId, (status, code), photo, new Extras(null, preview, null));

    private static Task AssertRefusedAsync(
        HttpClient client,
        Guid jobId,
        HttpStatusCode status,
        string code,
        byte[] photo,
        Action<Dictionary<string, string>> change) =>
        AssertRefusedAsync(client, jobId, (status, code), photo, new Extras(null, null, change));

    private static async Task AssertRefusedAsync(
        HttpClient client,
        Guid jobId,
        (HttpStatusCode Status, string Code) expected,
        byte[] photo,
        Extras extras)
    {
        var (status, code) = expected;
        var url = $"/api/jobs/{jobId}/photos/{Guid.NewGuid()}";
        var response = await PhotoUploads.PutAsync(client, url, photo, extras.Sha, extras.Preview, extras.Change);
        Assert.Equal(status, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
    }

    private sealed record Extras(string? Sha, byte[]? Preview, Action<Dictionary<string, string>>? Change);
}
