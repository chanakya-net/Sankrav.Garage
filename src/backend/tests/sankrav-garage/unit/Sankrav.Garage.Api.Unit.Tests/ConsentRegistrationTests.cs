using System.Net;
using System.Text.Json;
using MessageBridge.Publisher;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;
using static Sankrav.Garage.Api.Unit.Tests.CustomerMessagingTests;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>How a customer's saved Yes is registered with Sankrav Messages before a message leaves.</summary>
public sealed class ConsentRegistrationTests
{
    [Theory]
    [InlineData(HttpStatusCode.NoContent, ConsentOutcome.Registered)]
    [InlineData(HttpStatusCode.Conflict, ConsentOutcome.Rejected)]
    [InlineData(HttpStatusCode.BadRequest, ConsentOutcome.Rejected)]
    [InlineData(HttpStatusCode.Unauthorized, ConsentOutcome.Unavailable)]
    [InlineData(HttpStatusCode.Forbidden, ConsentOutcome.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ConsentOutcome.Unavailable)]
    public async Task Consent_IsRegisteredWithItsOwnToken_AndSaysHowItWasCollected(HttpStatusCode status, ConsentOutcome expected)
    {
        using var handler = new ScriptedHandler((status, ""));
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(Substitute.For<IMessageBridgePublisher>(), http);
        var answeredAt = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.FromHours(5.5));
        var consent = new CustomerConsent("ref-1", "job_received", "+919876543210", answeredAt);

        Assert.Equal(expected, await messaging.RegisterConsentAsync(consent, TestContext.Current.CancellationToken));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(("https://messages.example/product/contact", "Bearer contact-token"), (request.Uri, request.Authorization));
        using var body = JsonDocument.Parse(request.Body);
        string? Text(string name) => body.RootElement.GetProperty(name).GetString();
        Assert.Equal(("consent:ref-1:job_received", "Grant", ""), (Text("eventId"), Text("kind"), Text("tenant")));
        Assert.Equal(("job_received", "ref-1", "+919876543210"), (Text("purpose"), Text("reference"), Text("recipient")));
        Assert.Equal(("notice-v1", "garage-staff-default-on"), (Text("notice"), Text("source")));
        Assert.Equal(("2026-12-25T04:30:00+00:00", "2126-12-25T04:30:00+00:00"), (Text("effective"), Text("until")));
        Assert.DoesNotContain(consent.PhoneNumber, consent.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAContactToken_NothingIsRegistered_AndOnlyALocalSetupMayStart()
    {
        using var handler = new ScriptedHandler();
        using var http = new HttpClient(handler, disposeHandler: false);
        var settings = Settings("https://messages.example", contactToken: "");
        using var messaging = new SankravMessaging(
            Options.Create(settings), Substitute.For<IMessageBridgePublisher>(), NullLogger<SankravMessaging>.Instance, http);

        var consent = new CustomerConsent("ref-1", "job_received", "+919876543210", DateTimeOffset.UtcNow);
        Assert.Equal(ConsentOutcome.Registered, await messaging.RegisterConsentAsync(consent, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
        Assert.Empty(Failures(settings, true, Broker, Key));
        Assert.Single(Failures(settings, false, Broker, Key));
    }

    [Theory]
    [InlineData(" ", "notice-v1")]
    [InlineData("\n", "notice-v1")]
    [InlineData("contact-token\n", "notice-v1")]
    [InlineData("contact-token", "")]
    [InlineData("contact-token", "notice v1")]
    public void AContactTokenOrNotice_ThatMessagesCannotUse_StopsTheStart(string token, string notice)
    {
        var settings = Settings("https://messages.example", token, notice);
        Assert.NotEmpty(Failures(settings, false, Broker, Key));
        Assert.NotEmpty(Failures(settings, true, Broker, Key));
    }

    [Fact]
    public async Task Consent_WhenMessagesCannotBeReached_IsUnavailable_AndACancelledRunStops()
    {
        var consent = new CustomerConsent("ref-1", "job_received", "+919876543210", DateTimeOffset.UtcNow);
        using var handler = new UnreachableHandler();
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(Substitute.For<IMessageBridgePublisher>(), http);
        using var stopped = new CancellationTokenSource();

        Assert.Equal(ConsentOutcome.Unavailable, await messaging.RegisterConsentAsync(consent, stopped.Token));
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => messaging.RegisterConsentAsync(consent, stopped.Token));
    }

    [Fact]
    public async Task Consent_NamesTheWordingTheCustomerAnswered()
    {
        using var handler = new ScriptedHandler((HttpStatusCode.NoContent, ""));
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(Substitute.For<IMessageBridgePublisher>(), http);
        var consent = new CustomerConsent("ref-1", "job_received", "+919876543210", DateTimeOffset.UtcNow) { Notice = "notice-v0" };

        await messaging.RegisterConsentAsync(consent, TestContext.Current.CancellationToken);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.Equal("notice-v0", body.RootElement.GetProperty("notice").GetString());
        Assert.Equal("notice-v1", messaging.ConsentNotice);
        Assert.Null(new DisabledCustomerMessaging().ConsentNotice);
    }

    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Messages is down");
    }
}
