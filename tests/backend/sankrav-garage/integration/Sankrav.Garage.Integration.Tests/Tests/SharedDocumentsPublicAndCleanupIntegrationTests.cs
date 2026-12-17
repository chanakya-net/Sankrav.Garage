using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Documents;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class SharedDocumentsPublicAndCleanupIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    [Fact]
    public async Task PublicLink_AccessCodeSessionReuseResendRevokeHeadersAndLogRedaction()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, job, link) = await SetupSharedLinkAsync(factory, "pub-owner1@g.in", "KL07EF1111", "ravi.customer@gmail.com");
        var mail = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        Assert.DoesNotContain(mail.AccessCode, link.Url, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Apex Motors", mail.WorkshopName);

        var path = new Uri(link.Url).AbsolutePath;
        using var cust = factory.CreateClient();
        var promptResp = await cust.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, promptResp.StatusCode);
        AssertPublicSecurityHeaders(promptResp);
        var promptHtml = await promptResp.Content.ReadAsStringAsync();
        Assert.Contains("r•••@g•••.com", promptHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("KL07EF1111", promptHtml, StringComparison.Ordinal);

        var normalizedCode = mail.AccessCode.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        var openResp = await PostCodeAsync(cust, $"{path}/open", normalizedCode);
        Assert.Equal(HttpStatusCode.OK, openResp.StatusCode);
        var sessionCookie = AssertSessionCookieAndExtract(openResp);
        var docHtml = await openResp.Content.ReadAsStringAsync();
        Assert.Contains("This is not an invoice", docHtml, StringComparison.Ordinal);
        Assert.Contains("KL07EF1111", docHtml, StringComparison.Ordinal);

        var pdfResp = await GetWithCookieAsync(cust, $"{path}/pdf", sessionCookie);
        Assert.Equal(HttpStatusCode.OK, pdfResp.StatusCode);
        Assert.Equal("application/pdf", pdfResp.Content.Headers.ContentType?.MediaType);

        // 31 min elapsed: session expired, same code works days later; repeat open does not duplicate history.
        clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetWithCookieAsync(cust, $"{path}/pdf", sessionCookie)).StatusCode);
        clock.Advance(TimeSpan.FromDays(3));
        var sessionCookie2 = AssertSessionCookieAndExtract(await PostCodeAsync(cust, $"{path}/open", mail.AccessCode));

        // Recording a copy-link share logs method=copy distinct from native share, and repeat open logged once.
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await owner.Client.PostAsJsonAsync(
                $"/api/document-links/{link.Id}/shared",
                new RecordLinkSharedRequest("copy"),
                GarageApiFactory.JsonOptions)).StatusCode);
        var history = await GarageActors.ReadAsync<IReadOnlyList<JobEventDto>>(
            await owner.Client.GetAsync($"/api/jobs/{job.Id}/history"));
        Assert.Single(history, e => e.Kind == JobEventKind.DocumentOpenedByCustomer);
        var sharedEvt = Assert.Single(history, e => e.Kind == JobEventKind.DocumentLinkShared);
        Assert.Contains(sharedEvt.Changes, c => c.Field == "method" && c.To == "copy");

        // Resend invalidates old code & old session; revoke kills active session.
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PostAsync($"/api/document-links/{link.Id}/resend-code", null)).StatusCode);
        var mail2 = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostCodeAsync(cust, $"{path}/open", mail.AccessCode)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetWithCookieAsync(cust, $"{path}/pdf", sessionCookie2)).StatusCode);
        var sessionCookie3 = AssertSessionCookieAndExtract(await PostCodeAsync(cust, $"{path}/open", mail2.AccessCode));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/document-links/{link.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetWithCookieAsync(cust, $"{path}/pdf", sessionCookie3)).StatusCode);

        AssertSecretsAbsentFromLogs(
            factory,
            path[(path.LastIndexOf('/') + 1)..],
            mail.AccessCode,
            mail2.AccessCode,
            "ravi.customer@gmail.com");
    }

    [Fact]
    public async Task WrongCodes_LockForOneHourAt10AndUntilStaffResendAt30InADay()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: azurite.ConnectionString);
        var (owner, _, link) = await SetupSharedLinkAsync(factory, "pub-owner2@g.in", "KL07EF2222", "ravi2@gmail.com");
        var mail = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        var openPath = $"{new Uri(link.Url).AbsolutePath}/open";
        using var cust = factory.CreateClient();

        for (var i = 1; i <= 9; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostCodeAsync(cust, openPath, "AAAA-BBBB")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostCodeAsync(cust, openPath, "AAAA-BBBB")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostCodeAsync(cust, openPath, mail.AccessCode)).StatusCode);

        clock.Advance(TimeSpan.FromMinutes(61));
        for (var i = 11; i <= 20; i++)
        {
            await PostCodeAsync(cust, openPath, "AAAA-BBBB");
        }

        clock.Advance(TimeSpan.FromMinutes(61));
        for (var i = 21; i <= 29; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostCodeAsync(cust, openPath, "AAAA-BBBB")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostCodeAsync(cust, openPath, "AAAA-BBBB")).StatusCode);
        clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostCodeAsync(cust, openPath, mail.AccessCode)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PostAsync($"/api/document-links/{link.Id}/resend-code", null)).StatusCode);
        var fresh = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        Assert.Equal(HttpStatusCode.OK, (await PostCodeAsync(cust, openPath, fresh.AccessCode)).StatusCode);
    }

    [Fact]
    public async Task NeutralPageParity_DeliveryShorteningAndCleanupTaskClearSecretsIdempotently()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "pub-owner3@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi", "KL07EF3333");
        var doc = await CreateIntakeDocAsync(owner.Client, job.Id, job.Revision);

        var revokedLink = await CreateLinkAsync(owner.Client, doc.Id, "revoked@gmail.com", 30, 7);
        var expiredLink = await CreateLinkAsync(owner.Client, doc.Id, "expired@gmail.com", 3, null);
        var deliveryLink = await CreateLinkAsync(owner.Client, doc.Id, "delivered@gmail.com", 10, 2);
        var mail1 = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        var mail2 = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        var mail3 = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        var deliveryCode = new[] { mail1, mail2, mail3 }.Single(m => m.RecipientEmail == "delivered@gmail.com").AccessCode;

        using var cust = factory.CreateClient();
        var deliveredPath = new Uri(deliveryLink.Url).AbsolutePath;
        Assert.Equal(HttpStatusCode.OK, (await PostCodeAsync(cust, $"{deliveredPath}/open", deliveryCode)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/document-links/{revokedLink.Id}")).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var persistence = scope.ServiceProvider.GetRequiredService<IDocumentPersistence>();
            var shortened = await persistence.ShortenLinksOnJobDeliveredAsync(
                owner.Workshop.Id,
                job.Id,
                clock.GetUtcNow().AddDays(2),
                CancellationToken.None);
            Assert.Equal(1, shortened);
        }

        clock.Advance(TimeSpan.FromDays(5));
        await AssertAllLinksShowEffectiveEndReasonAsync(owner.Client, job.Id);
        await AssertFourNeutralPagesMatchAsync(cust, revokedLink.Url, expiredLink.Url, deliveredPath);

        var cleanup = factory.Services.GetRequiredService<DocumentLinkCleanup>();
        Assert.Equal(2, (await cleanup.RunOnceAsync(CancellationToken.None)).LinksEnded);
        var secondRun = await cleanup.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, secondRun.LinksEnded);
        Assert.Equal(0, secondRun.SessionsDeleted);

        await AssertStuckQueuedEmailMarkedFailedAsync(factory, owner.Client, job.Id, doc.Id, clock, cleanup);
        await AssertSecretsClearedAndHistoryRecordedAsync(db.MigratorConnectionString, owner.Client, job.Id);
    }

    private static async Task AssertAllLinksShowEffectiveEndReasonAsync(HttpClient ownerClient, Guid jobId)
    {
        var docs = await GarageActors.ReadAsync<JobDocumentsDto>(await ownerClient.GetAsync($"/api/jobs/{jobId}/documents"));
        Assert.All(docs.Versions[0].Links, l => Assert.NotNull(l.EndReason));
    }

    private static async Task AssertStuckQueuedEmailMarkedFailedAsync(
        GarageApiFactory factory,
        HttpClient ownerClient,
        Guid jobId,
        Guid docId,
        MutableTimeProvider clock,
        DocumentLinkCleanup cleanup)
    {
        factory.EmailSender.SimulateOutage = true;
        var stuckLink = await CreateLinkAsync(ownerClient, docId, "stuck@gmail.com", 30, 7);
        clock.Advance(TimeSpan.FromMinutes(25));
        var stuckCleanup = await cleanup.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, stuckCleanup.StaleQueuedEmailsFailed);
        var docs = await GarageActors.ReadAsync<JobDocumentsDto>(await ownerClient.GetAsync($"/api/jobs/{jobId}/documents"));
        var stuckDto = docs.Versions[0].Links.Single(l => l.Id == stuckLink.Id);
        Assert.Equal(DocumentCodeEmailStatus.Failed, stuckDto.CodeEmailStatus);
    }

    private static async Task<(WorkshopActor Owner, JobDetailDto Job, CreatedDocumentLinkDto Link)> SetupSharedLinkAsync(
        GarageApiFactory factory,
        string ownerEmail,
        string plate,
        string customerEmail)
    {
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", ownerEmail, "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi Kumar", plate);
        var doc = await CreateIntakeDocAsync(owner.Client, job.Id, job.Revision);
        var link = await CreateLinkAsync(owner.Client, doc.Id, customerEmail, 30, 7);
        return (owner, job, link);
    }

    private static async Task AssertFourNeutralPagesMatchAsync(
        HttpClient cust,
        string revokedUrl,
        string expiredUrl,
        string deliveredPath)
    {
        var madeUpHtml = await AssertNeutralUnavailableAsync(cust, "/d/completely-made-up-token-1234567890");
        var revokedHtml = await AssertNeutralUnavailableAsync(cust, new Uri(revokedUrl).AbsolutePath);
        var expiredHtml = await AssertNeutralUnavailableAsync(cust, new Uri(expiredUrl).AbsolutePath);
        var deliveredHtml = await AssertNeutralUnavailableAsync(cust, deliveredPath);
        Assert.Equal(madeUpHtml, revokedHtml);
        Assert.Equal(madeUpHtml, expiredHtml);
        Assert.Equal(madeUpHtml, deliveredHtml);
        Assert.DoesNotContain("<form", madeUpHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Apex Motors", madeUpHtml, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertSecretsClearedAndHistoryRecordedAsync(string migratorConn, HttpClient ownerClient, Guid jobId)
    {
        await using var migrator = new NpgsqlConnection(migratorConn);
        await migrator.OpenAsync();
        await using var checkCmd = new NpgsqlCommand(
            """
            SELECT count(*) FROM document_links
            WHERE ended_at IS NOT NULL AND (token_hash IS NOT NULL OR access_code_hash IS NOT NULL OR recipient_email IS NOT NULL)
            """,
            migrator);
        Assert.Equal(0L, (long)(await checkCmd.ExecuteScalarAsync())!);

        await using var sessCmd = new NpgsqlCommand("SELECT count(*) FROM document_view_sessions", migrator);
        Assert.Equal(0L, (long)(await sessCmd.ExecuteScalarAsync())!);

        var historyResp = await ownerClient.GetAsync($"/api/jobs/{jobId}/history");
        Assert.Equal(HttpStatusCode.OK, historyResp.StatusCode);
        var history = await GarageActors.ReadAsync<IReadOnlyList<JobEventDto>>(historyResp);
        Assert.Contains(history, e => e.Kind == JobEventKind.DocumentLinkRevoked);
        Assert.Contains(history, e => e.Kind == JobEventKind.DocumentLinkExpired);
        Assert.Contains(history, e => e.Kind == JobEventKind.DocumentLinkDeletedAfterDelivery);
        var docs = await GarageActors.ReadAsync<JobDocumentsDto>(await ownerClient.GetAsync($"/api/jobs/{jobId}/documents"));
        Assert.Single(docs.Versions);
    }

    private static string AssertSessionCookieAndExtract(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookieHeader = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"path=/d/[^;\s]+", cookieHeader.ToLowerInvariant());
        return cookieHeader.Split(';')[0];
    }

    private static void AssertSecretsAbsentFromLogs(GarageApiFactory factory, params string[] secrets)
    {
        var logDump = string.Join('\n', factory.LogSink.Events.Select(e =>
            e.RenderMessage(CultureInfo.InvariantCulture) + " " + string.Join(' ', e.Properties.Values)));
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, logDump, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<HttpResponseMessage> GetWithCookieAsync(HttpClient client, string url, string cookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("Cookie", cookie);
        return await client.SendAsync(req);
    }

    private static async Task<DocumentVersionDto> CreateIntakeDocAsync(HttpClient client, Guid jobId, int revision) =>
        await GarageActors.ReadAsync<DocumentVersionDto>(await client.PostAsJsonAsync(
            $"/api/jobs/{jobId}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, revision, Guid.NewGuid(), "en-IN", []),
            GarageApiFactory.JsonOptions));

    private static async Task<CreatedDocumentLinkDto> CreateLinkAsync(
        HttpClient client,
        Guid docId,
        string email,
        int days,
        int? deliveryDays) =>
        await GarageActors.ReadAsync<CreatedDocumentLinkDto>(await client.PostAsJsonAsync(
            $"/api/documents/{docId}/links",
            new CreateDocumentLinkRequest(email, days, deliveryDays),
            GarageApiFactory.JsonOptions));

    private static async Task<HttpResponseMessage> PostCodeAsync(HttpClient client, string url, string code)
    {
        using var form = new FormUrlEncodedContent([new KeyValuePair<string, string>("code", code)]);
        return await client.PostAsync(url, form);
    }

    private static async Task<string> AssertNeutralUnavailableAsync(HttpClient client, string path)
    {
        var resp = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        AssertPublicSecurityHeaders(resp);
        return await resp.Content.ReadAsStringAsync();
    }

    private static void AssertPublicSecurityHeaders(HttpResponseMessage response)
    {
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("noindex, nofollow, noarchive", string.Join(", ", response.Headers.GetValues("X-Robots-Tag")));
        Assert.Equal("no-referrer", string.Join(", ", response.Headers.GetValues("Referrer-Policy")));
    }
}
