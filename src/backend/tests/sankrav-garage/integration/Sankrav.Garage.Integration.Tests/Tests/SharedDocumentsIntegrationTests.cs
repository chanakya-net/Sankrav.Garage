using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class SharedDocumentsIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    /// <summary>Minimal valid 1x1 baseline JPEG that both JpegInspector and Skia/QuestPDF decode cleanly.</summary>
    internal static readonly byte[] ValidTinyJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/"
        + "2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/"
        + "wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/"
        + "8QAFQEBAQAAAAAAAAAAAAAAAAAAAAX/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCdAB//2Q==");

    [Fact]
    public async Task CustomerEmail_OptionalValidatedShareableAndRedactedFromLogs()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "doc-owner1@g.in", "Apex Motors");

        var noEmail = await owner.Client.PostAsJsonAsync(
            "/api/customers",
            new CustomerRequest("No Email", "+91 98470 10001"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, noEmail.StatusCode);
        Assert.Null((await GarageActors.ReadAsync<CustomerDto>(noEmail)).Email);

        var badEmail = await owner.Client.PostAsJsonAsync(
            "/api/customers",
            new CustomerRequest("Bad Email", "+91 98470 10002", "not-valid"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);

        var first = await owner.Client.PostAsJsonAsync(
            "/api/customers",
            new CustomerRequest("Ravi", "+91 98470 10003", "  Family.Shared@Example.COM "),
            GarageApiFactory.JsonOptions);
        var second = await owner.Client.PostAsJsonAsync(
            "/api/customers",
            new CustomerRequest("Meera", "+91 98470 10004", "family.shared@example.com"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var firstDto = await GarageActors.ReadAsync<CustomerDto>(first);
        Assert.Equal("family.shared@example.com", firstDto.Email);

        var updated = await owner.Client.PutAsJsonAsync(
            $"/api/customers/{firstDto.Id}",
            new CustomerRequest("Ravi K", "+91 98470 10003", "ravi.updated@example.com"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("ravi.updated@example.com", (await GarageActors.ReadAsync<CustomerDto>(updated)).Email);

        // PATCH omitting email leaves the existing email intact; explicit null clears it.
        var patchOmit = await owner.Client.PatchAsJsonAsync(
            $"/api/customers/{firstDto.Id}",
            new { name = "Ravi Kumar", phone = "+91 98470 10003" },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, patchOmit.StatusCode);
        Assert.Equal("ravi.updated@example.com", (await GarageActors.ReadAsync<CustomerDto>(patchOmit)).Email);

        var patchClear = await owner.Client.PatchAsJsonAsync(
            $"/api/customers/{firstDto.Id}",
            new { name = "Ravi Kumar", phone = "+91 98470 10003", email = (string?)null },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, patchClear.StatusCode);
        Assert.Null((await GarageActors.ReadAsync<CustomerDto>(patchClear)).Email);

        var allLogs = string.Join(
            '\n',
            factory.LogSink.Events.Select(e =>
                e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture)
                + string.Join(' ', e.Properties.Values)));
        Assert.DoesNotContain("family.shared@example.com", allLogs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ravi.updated@example.com", allLogs, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<JobDetailDto> OpenWithEstimateAsync(HttpClient client)
    {
        var customer = await GarageActors.CreateCustomerAsync(client, "Ravi Kumar", "+91 90000 11111");
        var vehicle = await GarageActors.CreateVehicleAsync(client, customer.Id, "KL07AB1234");
        var request = GarageActors.OpenRequest(customer, vehicle);
        var missing = request with { Intake = request.Intake! with { RoughEstimatePaise = null } };
        var denied = await client.PostAsJsonAsync("/api/jobs", missing, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        var opened = await client.PostAsJsonAsync("/api/jobs", request, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var job = await GarageActors.ReadAsync<JobDetailDto>(opened);
        Assert.Equal(125_050, job.Intake.RoughEstimatePaise);
        var changed = request with { Intake = request.Intake! with { RoughEstimatePaise = 125_051 } };
        var conflict = await client.PostAsJsonAsync("/api/jobs", changed, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var invalid = request with { RequestKey = Guid.NewGuid(), Intake = request.Intake! with { RoughEstimatePaise = -1 } };
        var rejected = await client.PostAsJsonAsync("/api/jobs", invalid, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        return job;
    }

    [Fact]
    public async Task HiddenPricesAlsoProtectTheOpeningEstimateAndReceiptPdf()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "intake-owner@g.in", "Apex Motors");
        var job = await OpenWithEstimateAsync(owner.Client);
        var mechanic = await actors.AddStaffAsync(owner, "Manu", "intake-mech@g.in", WorkshopRole.Mechanic);
        var path = $"/api/jobs/{job.Id}";
        var created = await owner.Client.PostAsJsonAsync(
            $"{path}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, job.Revision, Guid.NewGuid(), "en-IN", []),
            GarageApiFactory.JsonOptions);
        var version = await GarageActors.ReadAsync<DocumentVersionDto>(created);
        Assert.Equal(125_050, version.Content!.RoughEstimatePaise);
        await WorkCalls.AssignAsync(owner.Client, job.Id, mechanic.MemberId);
        await WorkCalls.HidePricesFromMechanicsAsync(owner.Client);
        var detail = await GarageActors.ReadAsync<JobDetailDto>(await mechanic.Client.GetAsync(path));
        Assert.Null(detail.Intake.RoughEstimatePaise);
        var list = await GarageActors.ReadAsync<JobDocumentsDto>(await mechanic.Client.GetAsync($"{path}/documents"));
        Assert.Null(Assert.Single(list.Versions).Content!.RoughEstimatePaise);
        var pdf = await mechanic.Client.GetAsync($"/api/documents/{version.Id}/pdf");
        Assert.Equal(HttpStatusCode.Forbidden, pdf.StatusCode);

        await using var services = factory.Services.CreateAsyncScope();
        var documents = services.ServiceProvider.GetRequiredService<IDocumentPersistence>();
        var scope = new WorkshopScope(owner.Workshop.Id, mechanic.MemberId, WorkshopRole.Mechanic);
        var priced = await documents.LoadDocumentForPdfAsync(scope, version.Id, CancellationToken.None);
        Assert.Equal("Line.PricesHidden", priced.FirstError.Code);
    }

    [Fact]
    public async Task FrozenVersions_KeepChosenPhotosAfterJobPhotoDeleteAndHandleRetriesAndConflicts()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "doc-owner2@g.in", "Apex Motors");
        var job = await OpenWithEstimateAsync(owner.Client);

        var (p1, p2, p3) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await UploadValidPhotoAsync(owner.Client, job.Id, p1, PhotoKind.FuelGauge);
        await UploadValidPhotoAsync(owner.Client, job.Id, p2, PhotoKind.Inside);
        await UploadValidPhotoAsync(owner.Client, job.Id, p3, PhotoKind.Damage);

        var previewResp = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents/preview",
            new PreviewDocumentRequest(DocumentKind.Intake, job.Revision, "en-IN", [p1, p2]),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);
        var preview = await GarageActors.ReadAsync<DocumentPreviewDto>(previewResp);
        Assert.Equal(125_050, preview.Content.RoughEstimatePaise);
        Assert.Equal(2, preview.Photos.Count);
        Assert.Contains(preview.Photos, p => p.SourcePhotoId == p2 && p.Kind == PhotoKind.Inside);
        Assert.DoesNotContain(preview.Photos, p => p.SourcePhotoId == p3);

        var requestKey = Guid.NewGuid();
        var createReq = new CreateDocumentRequest(DocumentKind.Intake, job.Revision, requestKey, "en-IN", [p1, p2]);
        var firstCreate = await owner.Client.PostAsJsonAsync($"/api/jobs/{job.Id}/documents", createReq, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, firstCreate.StatusCode);
        var v1 = await GarageActors.ReadAsync<DocumentVersionDto>(firstCreate);
        Assert.Equal(1, v1.Version);
        Assert.Equal(2, v1.PhotoCount);

        // Retry with same key returns the exact same version.
        var retry = await owner.Client.PostAsJsonAsync($"/api/jobs/{job.Id}/documents", createReq, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(v1.Id, (await GarageActors.ReadAsync<DocumentVersionDto>(retry)).Id);

        // Delete a chosen photo from the job and edit the intake.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/jobs/{job.Id}/photos/{p1}")).StatusCode);
        var editResp = await owner.Client.PatchAsJsonAsync(
            $"/api/jobs/{job.Id}/intake",
            new ChangeJobIntakeRequest(
                job.Revision,
                new JobIntakeDto(50_000, 6, "Updated complaint", "Full service", null, null),
                null),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);
        var editedJob = await GarageActors.ReadAsync<JobDetailDto>(editResp);
        Assert.Equal(125_050, editedJob.Intake.RoughEstimatePaise);

        // Stale revision is refused with 409.
        var stale = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, job.Revision, Guid.NewGuid(), "en-IN", [p2]),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // Version 2 with new revision succeeds; version 1 remains frozen and its PDF still renders with both photos.
        var v2Resp = await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, editedJob.Revision, Guid.NewGuid(), "hi-IN", [p2]),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, v2Resp.StatusCode);
        var v2 = await GarageActors.ReadAsync<DocumentVersionDto>(v2Resp);
        Assert.Equal(2, v2.Version);
        Assert.Equal("Updated complaint", v2.Content?.Complaint);

        var pdfResp = await owner.Client.GetAsync($"/api/documents/{v1.Id}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdfResp.StatusCode);
        var pdfBytes = await pdfResp.Content.ReadAsByteArrayAsync();
        Assert.True(pdfBytes.Length > 1000 && pdfBytes[0] == (byte)'%' && pdfBytes[1] == (byte)'P');

        var list = await GarageActors.ReadAsync<JobDocumentsDto>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/documents"));
        Assert.Equal(2, list.Versions.Count);
        var storedV1 = list.Versions.Single(d => d.Id == v1.Id);
        Assert.Equal("Brakes squeal", storedV1.Content?.Complaint);
        Assert.Equal(2, storedV1.PhotoCount);
    }

    [Fact]
    public async Task RuntimeRole_CannotUpdateOrDeleteDocumentVersionsAndLinkTableHidesSecrets()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "doc-owner3@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Ravi Kumar", "KL07CD5678");

        var doc = await GarageActors.ReadAsync<DocumentVersionDto>(await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, job.Revision, Guid.NewGuid(), "en-IN", []),
            GarageApiFactory.JsonOptions));
        var link = await GarageActors.ReadAsync<CreatedDocumentLinkDto>(await owner.Client.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/links",
            new CreateDocumentLinkRequest("ravi@example.com", 30, 7),
            GarageApiFactory.JsonOptions));
        var mail = await factory.EmailSender.WaitForDocumentAccessCodeAsync();

        // Runtime role attempting UPDATE or DELETE on document_versions is refused by PostgreSQL privileges (42501).
        await using var runtime = new NpgsqlConnection(db.RuntimeConnectionString);
        await runtime.OpenAsync();
        await using (var tx = await runtime.BeginTransactionAsync())
        {
            await ExecSqlAsync(runtime, $"SELECT set_config('app.workshop_id', '{owner.Workshop.Id}', true);", tx);
            var updateEx = await Assert.ThrowsAsync<PostgresException>(() =>
                ExecSqlAsync(runtime, $"UPDATE document_versions SET language = 'ta-IN' WHERE id = '{doc.Id}'", tx));
            Assert.Equal("42501", updateEx.SqlState);
            await tx.RollbackAsync();
        }

        await using (var tx = await runtime.BeginTransactionAsync())
        {
            await ExecSqlAsync(runtime, $"SELECT set_config('app.workshop_id', '{owner.Workshop.Id}', true);", tx);
            var deleteEx = await Assert.ThrowsAsync<PostgresException>(() =>
                ExecSqlAsync(runtime, $"DELETE FROM document_versions WHERE id = '{doc.Id}'", tx));
            Assert.Equal("42501", deleteEx.SqlState);
            await tx.RollbackAsync();
        }

        // Even if a non-BYPASSRLS role is granted UPDATE/DELETE on document_versions, FORCE RLS blocks mutation.
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using (var grantCmd = new NpgsqlCommand("GRANT UPDATE, DELETE ON TABLE document_versions TO garage_app;", migrator))
        {
            await grantCmd.ExecuteNonQueryAsync();
        }

        await using (var tx = await runtime.BeginTransactionAsync())
        {
            await ExecSqlAsync(runtime, $"SELECT set_config('app.workshop_id', '{owner.Workshop.Id}', true);", tx);
            var updSql = $"UPDATE document_versions SET language = 'hi-IN' WHERE id = '{doc.Id}'";
            await using var updCmd = new NpgsqlCommand(updSql, runtime, tx);
            Assert.Equal(0, await updCmd.ExecuteNonQueryAsync());
            var delSql = $"DELETE FROM document_versions WHERE id = '{doc.Id}'";
            await using var delCmd = new NpgsqlCommand(delSql, runtime, tx);
            Assert.Equal(0, await delCmd.ExecuteNonQueryAsync());
            await tx.RollbackAsync();
        }

        // Reading document_links directly never reveals the working URL token or the plaintext access code.
        await using var readCmd = new NpgsqlCommand(
            $"SELECT encode(token_hash, 'hex'), encode(access_code_hash, 'hex') FROM document_links WHERE id = '{link.Id}'",
            migrator);
        await using var reader = await readCmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var rawToken = link.Url[(link.Url.LastIndexOf('/') + 1)..];
        Assert.DoesNotContain(rawToken, reader.GetString(0), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(64, reader.GetString(1).Length);
    }

    [Fact]
    public async Task WorkshopSettings_OwnerOnlyAndLinkValidationUpdatesCustomerEmailWithoutAffectingOldLinks()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "doc-owner4@g.in", "Apex Motors");
        var adviser = await actors.AddStaffAsync(owner, "Adviser", "doc-adv4@g.in", WorkshopRole.Adviser);

        Assert.Equal(HttpStatusCode.Forbidden, (await adviser.Client.GetAsync("/api/workshop/document-settings")).StatusCode);
        var defaultsResp = await owner.Client.GetAsync("/api/workshop/document-settings");
        var defaults = await GarageActors.ReadAsync<WorkshopDocumentSettingsDto>(defaultsResp);
        Assert.Equal(30, defaults.LinkDefaultDays);
        Assert.True(defaults.DeleteAfterDeliveryDefault);
        Assert.Equal(7, defaults.DeleteAfterDeliveryDays);

        var updated = await owner.Client.PutAsJsonAsync(
            "/api/workshop/document-settings",
            new UpdateDocumentSettingsRequest(45, false, 10),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(45, (await GarageActors.ReadAsync<WorkshopDocumentSettingsDto>(updated)).LinkDefaultDays);

        var job = await GarageActors.OpenJobAsync(owner.Client, "Sita", "MH12AB9999");
        var doc = await GarageActors.ReadAsync<DocumentVersionDto>(await adviser.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, job.Revision, Guid.NewGuid(), "en-IN", []),
            GarageApiFactory.JsonOptions));

        // 0 and 61 days and blank email are refused.
        var badZero = new CreateDocumentLinkRequest("sita@example.com", 0, 7);
        var badOver = new CreateDocumentLinkRequest("sita@example.com", 61, 7);
        var badBlank = new CreateDocumentLinkRequest("", 30, 7);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adviser.Client.PostAsJsonAsync($"/api/documents/{doc.Id}/links", badZero, GarageApiFactory.JsonOptions)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adviser.Client.PostAsJsonAsync($"/api/documents/{doc.Id}/links", badOver, GarageApiFactory.JsonOptions)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adviser.Client.PostAsJsonAsync($"/api/documents/{doc.Id}/links", badBlank, GarageApiFactory.JsonOptions)).StatusCode);

        // Creating link saves the email onto the customer record as well.
        var link = await GarageActors.ReadAsync<CreatedDocumentLinkDto>(await adviser.Client.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/links",
            new CreateDocumentLinkRequest("sita.first@example.com", 30, 7),
            GarageApiFactory.JsonOptions));
        var firstMail = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        Assert.Equal("sita.first@example.com", firstMail.RecipientEmail);

        var refreshedJob = await GarageActors.ReadAsync<JobDetailDto>(await adviser.Client.GetAsync($"/api/jobs/{job.Id}"));
        Assert.Equal("sita.first@example.com", refreshedJob.CustomerEmail);

        // Sending a one-off link to a family member with saveEmailToCustomer=false preserves customer's email.
        var familyLinkResp = await adviser.Client.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/links",
            new CreateDocumentLinkRequest("family.member@example.com", 30, 7, SaveEmailToCustomer: false),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, familyLinkResp.StatusCode);
        await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        var afterFamily = await GarageActors.ReadAsync<JobDetailDto>(await adviser.Client.GetAsync($"/api/jobs/{job.Id}"));
        Assert.Equal("sita.first@example.com", afterFamily.CustomerEmail);

        // Changing customer's email later does not change the existing link's email on resend.
        await adviser.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new CustomerRequest("Sita", "+91 90000 11111", "sita.second@example.com"),
            GarageApiFactory.JsonOptions);
        var resend = await adviser.Client.PostAsync($"/api/document-links/{link.Id}/resend-code", null);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        var resentMail = await factory.EmailSender.WaitForDocumentAccessCodeAsync();
        Assert.Equal("sita.first@example.com", resentMail.RecipientEmail);
    }

    [Fact]
    public async Task ListJobDocuments_ReportsAccuratePdfReadyStateWhenPdfIsMissingThenGenerated()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, photoStorageConnectionString: azurite.ConnectionString);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Owner", "doc-owner5@g.in", "Apex Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Anu", "KL07XY1010");
        var doc = await GarageActors.ReadAsync<DocumentVersionDto>(await owner.Client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, job.Revision, Guid.NewGuid(), Language: null, []),
            GarageApiFactory.JsonOptions));
        Assert.Equal("en-IN", doc.Language);
        Assert.True(doc.PdfReady);

        // Simulate missing PDF blob (e.g. initial render failed): staff list must report PdfReady = false.
        var blobStore = factory.Services.GetRequiredService<IDocumentBlobStore>();
        await blobStore.DeleteIfExistsAsync(DocumentBlobKeys.Pdf(owner.Workshop.Id, job.Id, doc.Id), CancellationToken.None);
        var missingList = await GarageActors.ReadAsync<JobDocumentsDto>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/documents"));
        Assert.Equal("en-IN", missingList.DefaultLanguage);
        Assert.False(Assert.Single(missingList.Versions).PdfReady);

        // Downloading PDF regenerates & stores it; subsequent list reports PdfReady = true.
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync($"/api/documents/{doc.Id}/pdf")).StatusCode);
        var readyList = await GarageActors.ReadAsync<JobDocumentsDto>(await owner.Client.GetAsync($"/api/jobs/{job.Id}/documents"));
        Assert.True(Assert.Single(readyList.Versions).PdfReady);
    }

    internal static async Task UploadValidPhotoAsync(HttpClient client, Guid jobId, Guid photoId, PhotoKind kind)
    {
        var resp = await PhotoUploads.PutAsync(
            client,
            $"/api/jobs/{jobId}/photos/{photoId}",
            ValidTinyJpeg,
            preview: ValidTinyJpeg,
            change: f => f["kind"] = kind.ToString());
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
    }

    private static async Task ExecSqlAsync(NpgsqlConnection conn, string sql, NpgsqlTransaction tx)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }
}
