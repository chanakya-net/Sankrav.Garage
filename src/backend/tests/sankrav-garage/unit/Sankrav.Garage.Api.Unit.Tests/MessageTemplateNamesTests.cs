using System.Net;
using System.Text.Json;
using MessageBridge.Contracts.V2;
using MessageBridge.Publisher;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;
using static Sankrav.Garage.Api.Unit.Tests.CustomerMessagingTests;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>The same template can have another ID in each Messages environment.</summary>
public sealed class MessageTemplateNamesTests
{
    private const string OwnName = "garage_intake_form";
    private const string PublishedId = "garage_inrake_car";

    private const string Manifest = """
        [{"key":"garage_inrake_car","locale":"en-US","variant":"Text","number":1,"category":"AUTHENTICATION","named":false,
          "header":[],"body":[{"name":"1","type":"Text","limit":15}],"buttons":[]},
         {"key":"garage_intake_form","locale":"en-US","variant":"Text","number":1,"category":"AUTHENTICATION","named":false,
          "header":[],"body":[{"name":"1","type":"Text","limit":15}],"buttons":[]},
         {"key":"garage_document_ready","locale":"en-US","variant":"Text","number":1,"category":"UTILITY","named":true,"header":[],
          "body":[{"name":"workshop","type":"Text","limit":64},{"name":"document","type":"Text","limit":64},
            {"name":"vehicle","type":"Text","limit":64},{"name":"phone","type":"Text","limit":64}],
          "buttons":[{"index":0,"type":"URL","prefix":"https://garage.example/","limit":128}]}]
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GarageKeepsItsOwnName_AndMessagesSeesOnlyItsOwnId()
    {
        var publisher = Substitute.For<IMessageBridgePublisher>();
        SendUtilityCommand? sent = null;
        publisher.PublishUtilityAsync(Arg.Do<SendUtilityCommand>(c => sent = c), Arg.Any<CancellationToken>())
            .Returns(new MessageBridgePublisherResult("id", "id", ""));
        using var handler = new ScriptedHandler((HttpStatusCode.OK, Manifest), (HttpStatusCode.NoContent, ""));
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(publisher, http);

        var templates = await messaging.GetTemplatesAsync(Token);
        await messaging.RegisterConsentAsync(new CustomerConsent("ref-1", OwnName, "+919876543210", DateTimeOffset.UtcNow), Token);
        await messaging.SendAsync(Message(), Token);

        // The other template that is published under Garage's own name is not the one from the settings.
        Assert.Equal([OwnName, "garage_document_ready"], templates.Select(t => t.Key));
        using var consent = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal(PublishedId, consent.RootElement.GetProperty("purpose").GetString());
        Assert.Equal(PublishedId, sent?.TemplateId);
    }

    [Fact]
    public async Task TheCheck_NamesTheTemplateThatCannotBeUsed()
    {
        using var handler = new ScriptedHandler((HttpStatusCode.OK, Manifest));
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(Substitute.For<IMessageBridgePublisher>(), http);

        var results = await new MessagingConnectionCheck(Options.Create(WithNames()), messaging).TemplatesAsync(Token);

        Assert.Equal(
            [
                new("Templates", true, "2 published to Garage"),
                new($"Template {PublishedId}", true, "ready"),
                new("Template garage_document_ready", true, "ready, its button opens https://garage.example/"),
                new("Template garage_job_received", false, "not published to Garage in en-US with the expected fields"),
            ],
            results);
    }

    [Theory]
    [InlineData(OwnName, PublishedId, true)]
    [InlineData("garage_intake", PublishedId, false)]
    [InlineData(OwnName, "", false)]
    [InlineData(OwnName, "two words", false)]
    [InlineData(OwnName, "garage_job_received", false)]
    public void AWrongName_StopsTheStart(string name, string id, bool valid)
    {
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(
            [
                new("Enabled", "true"), new("EnvironmentPrefix", "dev"), new("ApiBaseUrl", "https://messages.example"),
                new("StatusToken", "status"), new("ContactToken", "contact"), new("ConsentNotice", "notice-v1"),
                new($"TemplateNames:{name}", id),
            ])
            .Build()
            .Get<MessagingOptions>()!;

        Assert.Equal(id, settings.TemplateNames[name]);
        Assert.Equal(valid, Failures(settings, false, Broker, Key).Length == 0);
    }

    private static MessagingOptions WithNames() => new()
    {
        ApiBaseUrl = "https://messages.example",
        StatusToken = "status-token",
        ContactToken = "contact-token",
        ConsentNotice = "notice-v1",
        TemplateNames = new Dictionary<string, string> { [OwnName] = PublishedId },
    };

    private static SankravMessaging Create(IMessageBridgePublisher publisher, HttpClient http) =>
        new(Options.Create(WithNames()), publisher, NullLogger<SankravMessaging>.Instance, http);

    private static CustomerMessage Message() => new()
    {
        MessageId = Guid.NewGuid(),
        PhoneNumber = "+919876543210",
        ConsentReference = "ref-1",
        TransactionReference = "job-1",
        TemplateKey = OwnName,
        Locale = "en-US",
        Revision = 1,
        Category = "AUTHENTICATION",
        RequestedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30),
        Body = [new("1", "123456")],
    };
}
