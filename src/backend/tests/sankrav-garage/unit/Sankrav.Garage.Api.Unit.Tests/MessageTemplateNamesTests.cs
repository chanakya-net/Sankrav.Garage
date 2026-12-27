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
        [{"key":"garage_inrake_car","locale":"en-US","variant":"Text","number":2,"category":"AUTHENTICATION","named":false,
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
        Assert.Equal([(OwnName, 2), ("garage_document_ready", 1)], templates.Select(t => (t.Key, t.Number)));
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
                new("Template garage_estimate_ready", false, "not published to Garage"),
                new("Template garage_job_received", false, "not published to Garage"),
                new("Template garage_job_delayed", false, "not published to Garage"),
                new("Template garage_vehicle_ready", false, "not published to Garage"),
                new("Template garage_job_cancelled", false, "not published to Garage"),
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

    /// <summary>Messages allows 128 characters, and the ID of a consent also holds its reference.</summary>
    [Theory]
    [InlineData(87, true)]
    [InlineData(88, false)]
    public void AnIdThatIsTooLongForAConsent_IsRefused(int length, bool valid) =>
        Assert.Equal(valid, new MessageTemplateNames(new Dictionary<string, string> { [OwnName] = new('a', length) }).AreValid);

    /// <summary>A button without room for the token would leave every link unsent, so the check must not call it ready.</summary>
    [Theory]
    [InlineData(45, true)]
    [InlineData(44, false)]
    public async Task ALinkButtonThatIsTooShort_IsNotReady(int limit, bool ready)
    {
        var manifest = Manifest.Replace("\"limit\":128", $"\"limit\":{limit}", StringComparison.Ordinal);
        using var handler = new ScriptedHandler((HttpStatusCode.OK, manifest));
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(Substitute.For<IMessageBridgePublisher>(), http);

        var results = await new MessagingConnectionCheck(Options.Create(WithNames()), messaging).TemplatesAsync(Token);

        Assert.Equal(ready, results.Single(r => r.Step == "Template garage_document_ready").Passed);
    }

    /// <summary>Says what is published, so that nobody has to guess whether the template is missing or different.</summary>
    [Fact]
    public async Task ATemplateWithOtherFields_IsShownAsPublished()
    {
        var manifest = Manifest.Replace("""{"name":"1","type":"Text","limit":15}""",
            """{"name":"1","type":"Text","limit":15},{"name":"2","type":"Text","limit":60},{"name":"3","type":"Text","limit":60}""",
            StringComparison.Ordinal);
        using var handler = new ScriptedHandler((HttpStatusCode.OK, manifest));
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(Substitute.For<IMessageBridgePublisher>(), http);

        var results = await new MessagingConnectionCheck(Options.Create(WithNames()), messaging).TemplatesAsync(Token);

        Assert.Contains(
            new($"Template {PublishedId}", false,
                "published, but Garage cannot fill it (en-US AUTHENTICATION v2, body: 1, 2, 3, buttons: 0)"),
            results);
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
