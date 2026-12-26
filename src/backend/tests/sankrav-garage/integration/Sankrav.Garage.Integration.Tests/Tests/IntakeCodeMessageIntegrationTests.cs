using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Stage5 = Sankrav.Garage.Integration.Tests.Tests.EstimatesWorkAndHandoverIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>The access code of an intake receipt goes by WhatsApp when it can, and by email when it cannot.</summary>
[Collection("Garage Integration")]
public sealed class IntakeCodeMessageIntegrationTests(SharedPostgresFixture postgres, SharedAzuriteFixture azurite)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACustomerWithoutEmail_GetsTheCodeAndTheLink_AndTheCodeOpensTheReceipt()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp { Status = new MessageDeliveryStatus("Accepted", null, 1, false) };
        await using var factory = Factory(db, whatsApp);
        await JobMessageIntegrationTests.PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await JobMessageIntegrationTests.OwnerWithJobAsync(factory, "code-wa@g.in");

        var link = await GarageActors.ReadAsync<CreatedDocumentLinkDto>(await ShareAsync(owner.Client, job, null));

        Assert.True(link.LinkSentByWhatsApp);
        Assert.Equal("+91 •••••• 1111", link.RecipientEmailMasked);
        var code = await SentAsync(whatsApp, "garage_intake_form");
        var button = await SentAsync(whatsApp, "garage_document_ready");
        Assert.All([code, button], m => Assert.Equal("+919000011111", m.PhoneNumber));
        Assert.Equal("AUTHENTICATION", code.Category);
        Assert.Matches("^[0-9]{6}$", Assert.Single(code.Body).Value);
        Assert.True(code.ExpiresAt - code.RequestedAt <= TimeSpan.FromMinutes(90));
        var path = Assert.Single(button.Buttons).Value;
        Assert.EndsWith("/" + path, link.Url, StringComparison.Ordinal);
        // English only, whatever language staff or the receipt use.
        Assert.Equal(["Apex Motors", "intake receipt", "MH12AB1234"], button.Body.Take(3).Select(f => f.Value));
        Assert.Equal("en-US", button.Locale);
        Assert.Empty(factory.EmailSender.DocumentAccessCodes);

        using var visitor = factory.CreateClient();
        await OpenAsync(visitor, path, Assert.Single(code.Body).Value);
        Assert.Equal(DocumentCodeEmailStatus.Sent, await FinalStatusAsync(owner.Client, job.Id));
        await AssertRecordedAsync(owner.Client, job.Id, link.RecipientEmailMasked);
    }

    [Fact]
    public async Task AResend_IsANewCodeInANewMessage_WithoutTheLink()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await JobMessageIntegrationTests.PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await JobMessageIntegrationTests.OwnerWithJobAsync(factory, "code-resend@g.in");
        var link = await GarageActors.ReadAsync<CreatedDocumentLinkDto>(await ShareAsync(owner.Client, job, null));
        var first = await SentAsync(whatsApp, "garage_intake_form");

        var resent = await owner.Client.PostAsync($"/api/document-links/{link.Id}/resend-code", null, Token);

        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        var second = await SentAsync(whatsApp, "garage_intake_form", skip: 1);
        Assert.NotEqual(first.MessageId, second.MessageId);
        Assert.NotEqual(first.Body[0].Value, second.Body[0].Value);
        Assert.Single(whatsApp.Sent, m => m.TemplateKey == "garage_document_ready");
    }

    /// <summary>Refused on the spot by Messages, or a few seconds later by Meta.</summary>
    [Theory]
    [InlineData(CustomerMessageOutcome.Rejected, "Accepted")]
    [InlineData(CustomerMessageOutcome.Queued, "Rejected")]
    public async Task WhenWhatsAppRefusesTheCode_TheSameCodeGoesByEmailAndOpensTheReceipt(
        CustomerMessageOutcome outcome, string state)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp { Outcome = outcome, Status = new MessageDeliveryStatus(state, null, 1, false) };
        await using var factory = Factory(db, whatsApp);
        await JobMessageIntegrationTests.PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await JobMessageIntegrationTests.OwnerWithJobAsync(factory, "code-fallback@g.in");

        var shared = await ShareAsync(owner.Client, job, "ravi@example.com", save: true);
        Assert.Equal(HttpStatusCode.Created, shared.StatusCode);

        var mail = await factory.EmailSender.WaitForDocumentAccessCodeAsync(timeoutMs: 20000);
        Assert.Equal("ravi@example.com", mail.RecipientEmail);
        Assert.Matches("^[0-9]{6}$", mail.AccessCode);
        Assert.Equal((await SentAsync(whatsApp, "garage_intake_form")).Body[0].Value, mail.AccessCode);
        var link = await GarageActors.ReadAsync<CreatedDocumentLinkDto>(shared);
        using var visitor = factory.CreateClient();
        using var form = new FormUrlEncodedContent([new("code", mail.AccessCode)]);
        var opened = await visitor.PostAsync($"{new Uri(link.Url).AbsolutePath}/open", form, Token);
        Assert.Contains("MH12AB1234", await opened.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.Equal(DocumentCodeEmailStatus.Sent, await FinalStatusAsync(owner.Client, job.Id));
    }

    [Fact]
    public async Task AnotherPersonsEmail_OrACustomerWhoSaidNo_NeverUsesWhatsApp()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await JobMessageIntegrationTests.PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await JobMessageIntegrationTests.OwnerWithJobAsync(factory, "code-other@g.in");

        Assert.Equal(HttpStatusCode.Created, (await ShareAsync(owner.Client, job, "family@example.com")).StatusCode);
        Assert.Equal("family@example.com", (await factory.EmailSender.WaitForDocumentAccessCodeAsync()).RecipientEmail);

        var declined = await owner.Client.PutAsJsonAsync(
            $"/api/customers/{job.CustomerId}",
            new CustomerRequest("Ravi", "+91 90000 11111", MessagesAllowed: false),
            GarageApiFactory.JsonOptions,
            Token);
        Assert.Equal(HttpStatusCode.OK, declined.StatusCode);
        var refused = await ShareAsync(owner.Client, job, null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("DocumentLink.EmailRequired", await refused.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.Empty(whatsApp.Sent);
    }

    [Fact]
    public async Task WhenWhatsAppRefusesTheCode_AndThereIsNoEmail_StaffSeeThatItFailed()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp { Status = new MessageDeliveryStatus("Rejected", null, 1, false) };
        await using var factory = Factory(db, whatsApp);
        await JobMessageIntegrationTests.PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await JobMessageIntegrationTests.OwnerWithJobAsync(factory, "code-failed@g.in");

        Assert.Equal(HttpStatusCode.Created, (await ShareAsync(owner.Client, job, null)).StatusCode);

        Assert.Equal(DocumentCodeEmailStatus.Failed, await FinalStatusAsync(owner.Client, job.Id));
        Assert.Empty(factory.EmailSender.DocumentAccessCodes);
    }

    [Fact]
    public async Task AnEstimate_KeepsTheLongCodeByEmail_EvenForACustomerWithWhatsApp()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        var whatsApp = new FakeWhatsApp();
        await using var factory = Factory(db, whatsApp);
        await JobMessageIntegrationTests.PublishTemplateAsync(factory, whatsApp);
        var (owner, job) = await JobMessageIntegrationTests.OwnerWithJobAsync(factory, "code-estimate@g.in");
        var work = await Stage5.AddLineAsync(
            owner.Client, job.Id, job.Revision, Stage5.Line(JobLineKind.Part, "Brake pads", "set", "1", 10_000));
        var estimate = await Stage5.CreateEstimateAsync(owner.Client, job.Id, work.Revision);

        var shared = await owner.Client.PostAsJsonAsync(
            $"/api/documents/{estimate.Document.Id}/links",
            new CreateDocumentLinkRequest("ravi@example.com", 30, 7),
            GarageApiFactory.JsonOptions,
            Token);

        Assert.False((await GarageActors.ReadAsync<CreatedDocumentLinkDto>(shared)).LinkSentByWhatsApp);
        Assert.Matches("^[2-9A-Z]{4}-[2-9A-Z]{4}$", (await factory.EmailSender.WaitForDocumentAccessCodeAsync()).AccessCode);
        Assert.Empty(whatsApp.Sent);
    }

    private GarageApiFactory Factory(ClonedGarageDatabase db, FakeWhatsApp whatsApp) =>
        JobMessageIntegrationTests.Factory(db, whatsApp, photoStorage: azurite.ConnectionString);

    private static async Task<HttpResponseMessage> ShareAsync(HttpClient client, JobDetailDto job, string? email, bool save = false)
    {
        var document = await GarageActors.ReadAsync<DocumentVersionDto>(await client.PostAsJsonAsync(
            $"/api/jobs/{job.Id}/documents",
            new CreateDocumentRequest(DocumentKind.Intake, job.Revision, Guid.NewGuid(), "en-IN", []),
            GarageApiFactory.JsonOptions,
            Token));
        return await client.PostAsJsonAsync(
            $"/api/documents/{document.Id}/links",
            new CreateDocumentLinkRequest(email, 30, 7, save),
            GarageApiFactory.JsonOptions,
            Token);
    }

    private static async Task AssertRecordedAsync(HttpClient client, Guid jobId, string recipient)
    {
        var history = await client.GetFromJsonAsync<List<JobEventDto>>(
            $"/api/jobs/{jobId}/history", GarageApiFactory.JsonOptions, Token);
        Assert.Contains(history!, e => e.Kind == JobEventKind.DocumentCodeEmailed && e.Changes.Any(c => c.To == recipient));
    }

    private static async Task OpenAsync(HttpClient visitor, string path, string code)
    {
        var prompt = await visitor.GetStringAsync($"/{path}", Token);
        Assert.Contains("1111", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("email", prompt, StringComparison.OrdinalIgnoreCase);
        using var form = new FormUrlEncodedContent([new("code", code)]);
        var opened = await visitor.PostAsync($"/{path}/open", form, Token);
        Assert.Contains("MH12AB1234", await opened.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
    }

    private static async Task<CustomerMessage> SentAsync(FakeWhatsApp whatsApp, string template, int skip = 0)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (whatsApp.Sent.Where(m => m.TemplateKey == template).Skip(skip).FirstOrDefault() is { } message)
            {
                return message;
            }

            await Task.Delay(100, Token);
        }

        throw new TimeoutException($"No {template} message was sent.");
    }

    /// <summary>The first status check comes five seconds after the message is handed over.</summary>
    private static async Task<DocumentCodeEmailStatus> FinalStatusAsync(HttpClient client, Guid jobId)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var documents = await client.GetFromJsonAsync<JobDocumentsDto>(
                $"/api/jobs/{jobId}/documents", GarageApiFactory.JsonOptions, Token);
            var status = Assert.Single(Assert.Single(documents!.Versions).Links).CodeEmailStatus;
            if (status != DocumentCodeEmailStatus.Queued)
            {
                return status;
            }

            await Task.Delay(250, Token);
        }

        return DocumentCodeEmailStatus.Queued;
    }
}
