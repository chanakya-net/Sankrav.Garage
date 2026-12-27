using System.Net;
using System.Text.Json;
using ErrorOr;
using MessageBridge.Contracts.V2;
using MessageBridge.Publisher;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RabbitMQ.Client.Exceptions;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;
using Sankrav.Garage.Infrastructure.Observability;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class CustomerMessagingTests
{
    internal const string Broker = "amqps://user:pass@broker.example/%2F";
    internal static readonly string Key = Convert.ToBase64String(new byte[32]);

    [Fact]
    public async Task ByDefault_MessagingIsOff_AndThePublisherIsNotRegistered()
    {
        var services = Wire([]);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IMessageBridgePublisher));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(MessageTemplateWorker));
        await using var provider = services.BuildServiceProvider();
        var messaging = provider.GetRequiredService<ICustomerMessaging>();
        Assert.False(messaging.IsEnabled);
        Assert.Equal(CustomerMessageOutcome.Disabled, await messaging.SendAsync(Message(), TestContext.Current.CancellationToken));
        var check = Assert.Single(await provider.GetRequiredService<MessagingConnectionCheck>()
            .RunAsync(TestContext.Current.CancellationToken));
        Assert.False(check.Passed);
    }

    [Fact]
    public void Enabled_UsesTheApplicationOnlyRoute()
    {
        var services = Wire(
        [
            new("Messaging:Enabled", "true"),
            new("Messaging:EnvironmentPrefix", "metatest"),
        ]);
        Assert.Contains(services, d => d.ImplementationType == typeof(MessageTemplateWorker));
        using var provider = services.BuildServiceProvider();

        var publisher = provider.GetRequiredService<IOptions<MessageBridgePublisherOptions>>().Value;
        Assert.True(publisher.ApplicationOnly);
        Assert.Equal("sankrav-garage", publisher.UtilityApplication);
        Assert.Equal("metatest", publisher.EnvironmentPrefix);
        Assert.Equal(MessagingOptions.ConnectionVariable, publisher.UtilityConnectionVariable);
        Assert.Equal(MessagingOptions.EncryptionKeyVariable, publisher.UtilityKeyVariable);
    }

    [Theory]
    [InlineData("https://messages.example", Broker, false, true)]
    [InlineData("https://messages.example", "amqp://user:pass@broker/%2F", true, true)]
    [InlineData("https://messages.example", "amqp://user:pass@broker/%2F", false, false)]
    [InlineData("https://messages.example", "amqps://broker.example/%2F", false, false)]
    [InlineData("https://messages.example", null, true, false)]
    [InlineData("http://messages.example", Broker, true, false)]
    [InlineData("https://messages.example/product", Broker, true, false)]
    public void Connection_MustBeProtectedAndComplete(string api, string? broker, bool local, bool valid)
    {
        var failures = Failures(Settings(api), local, broker, Key);
        Assert.Equal(valid, failures.Length == 0);
        Assert.DoesNotContain(failures, f => f.Contains("pass", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not base64")]
    [InlineData("AAAA")]
    public void EncryptionKey_MustBe32Bytes(string? key) =>
        Assert.Single(Failures(Settings("https://messages.example"), false, Broker, key));

    [Fact]
    public async Task Send_MapsTheMessage_WithoutATenant()
    {
        var publisher = Substitute.For<IMessageBridgePublisher>();
        SendUtilityCommand? sent = null;
        publisher.PublishUtilityAsync(Arg.Do<SendUtilityCommand>(c => sent = c), Arg.Any<CancellationToken>())
            .Returns(new MessageBridgePublisherResult("id", "id", ""));
        using var messaging = Create(publisher);
        var message = Message();

        Assert.Equal(CustomerMessageOutcome.Queued, await messaging.SendAsync(message, TestContext.Current.CancellationToken));
        Assert.NotNull(sent);
        Assert.True(sent.ApplicationOnly);
        Assert.Empty(sent.TenantId);
        Assert.Equal(message.MessageId.ToString("N"), sent.MessageId);
        Assert.Equal("JC-1042", Assert.Single(sent.BodyParameters).Value);
        Assert.True(UtilityWire.Valid(sent, DateTimeOffset.UtcNow));
        Assert.DoesNotContain(message.PhoneNumber, message.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestRecipient_GetsEveryMessage_InsteadOfTheCustomer()
    {
        var publisher = Substitute.For<IMessageBridgePublisher>();
        SendUtilityCommand? sent = null;
        publisher.PublishUtilityAsync(Arg.Do<SendUtilityCommand>(c => sent = c), Arg.Any<CancellationToken>())
            .Returns(new MessageBridgePublisherResult("id", "id", ""));
        var options = Options.Create(Settings("https://messages.example", testRecipient: "90000 00001"));
        using var messaging = new SankravMessaging(options, publisher, NullLogger<SankravMessaging>.Instance, null);

        await messaging.SendAsync(Message(), TestContext.Current.CancellationToken);

        Assert.Equal("+919000000001", sent?.PhoneNumber);
    }

    [Theory]
    [InlineData("9000000001", true, true)]
    [InlineData("9000000001", false, false)]
    [InlineData("12345", true, false)]
    public void TestRecipient_IsOnlyForLocalUse_AndMustBeAnIndianMobile(string number, bool local, bool valid) =>
        Assert.Equal(valid, Failures(Settings("https://messages.example", testRecipient: number), local, Broker, Key).Length == 0);

    /// <summary>Without a test number, a developer's machine would write to real customers.</summary>
    [Theory]
    [InlineData("Development", "", false)]
    [InlineData("Development", "9000000001", true)]
    [InlineData("Testing", "", true)]
    [InlineData("Production", "", true)]
    public void Development_NeedsATestRecipient(string environment, string number, bool valid)
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(environment);
        var result = new MessagingOptionsValidator(host).Validate(null, Settings("https://messages.example", testRecipient: number));
        Assert.Equal(!valid, (result.Failures ?? []).Any(f => f.Contains("TestRecipient is required", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(60, true)]
    [InlineData(61, false)]
    [InlineData(-1, false)]
    public void TheWaitOfAChangeNotice_IsAtMostAnHour(int minutes, bool valid)
    {
        var settings = new MessagingOptions
        {
            Enabled = true,
            EnvironmentPrefix = "metatest",
            ApiBaseUrl = "https://messages.example",
            StatusToken = "status-token",
            ContactToken = "contact-token",
            ConsentNotice = "notice-v1",
            ChangeNoticeDelay = TimeSpan.FromMinutes(minutes),
        };
        Assert.Equal(valid, Failures(settings, false, Broker, Key).Length == 0);
        Assert.Equal(TimeSpan.FromMinutes(5), new MessagingOptions().ChangeNoticeDelay);
    }

    [Fact]
    public async Task Send_TellsAWrongMessageFromABrokerFailure()
    {
        var publisher = Substitute.For<IMessageBridgePublisher>();
        using var messaging = Create(publisher);

        publisher.PublishUtilityAsync(Arg.Any<SendUtilityCommand>(), Arg.Any<CancellationToken>())
            .Returns(Error.Validation("utility.invalid"));
        Assert.Equal(CustomerMessageOutcome.Rejected, await messaging.SendAsync(Message(), TestContext.Current.CancellationToken));

        publisher.PublishUtilityAsync(Arg.Any<SendUtilityCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new BrokerUnreachableException(new IOException()));
        Assert.Equal(CustomerMessageOutcome.Unavailable, await messaging.SendAsync(Message(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reads_UseTheStatusToken_AndTreatAnUnknownMessageAsNull()
    {
        const string manifest = """
            [{"key":"job_received","locale":"en-US","variant":"Text","number":3,"category":"UTILITY","authentication":null,
              "named":false,"header":[],"body":[{"name":"1","type":"Text","limit":80}],"buttons":[]}]
            """;
        const string status = """
            {"id":"3f0c7c0e-7c0f-4d5e-9a55-0b6f3c1f2a11","messageId":"x","messageType":"SendUtilityCommand",
              "nextEligibleAt":null,"state":"Pending","reason":null,"version":1,"conflict":false}
            """;
        using var handler = new ScriptedHandler((HttpStatusCode.OK, manifest), (HttpStatusCode.OK, status), (HttpStatusCode.NotFound, ""));
        using var http = new HttpClient(handler, disposeHandler: false);
        using var messaging = Create(Substitute.For<IMessageBridgePublisher>(), http);
        var id = Guid.NewGuid();

        var template = Assert.Single(await messaging.GetTemplatesAsync(TestContext.Current.CancellationToken));
        Assert.Equal(("job_received", 3, "1"), (template.Key, template.Number, Assert.Single(template.Body).Name));
        Assert.Equal("Pending", (await messaging.GetStatusAsync(id, TestContext.Current.CancellationToken))?.State);
        Assert.Null(await messaging.GetStatusAsync(id, TestContext.Current.CancellationToken));
        Assert.Equal("https://messages.example/product/manifest", handler.Requests[0].Uri);
        Assert.Equal($"https://messages.example/product/messages/{id:N}/status", handler.Requests[1].Uri);
        Assert.All(handler.Requests, r => Assert.Equal("Bearer status-token", r.Authorization));
    }

    [Fact]
    public async Task TemplateWorker_KeepsRunning_WhenMessagesIsDownAtStart()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddScoped<MessageTemplateCatalog>(_ =>
        {
            Interlocked.Increment(ref calls);
            throw new HttpRequestException("Messages is down");
        });
        await using var provider = services.BuildServiceProvider();
        using var worker = new MessageTemplateWorker(
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<MessageTemplateWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        for (var wait = 0; wait < 500 && Volatile.Read(ref calls) == 0; wait++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.False(worker.ExecuteTask!.IsCompleted);
        await worker.StopAsync(TestContext.Current.CancellationToken);
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
    }

    [Fact]
    public void BrokerCredentials_AreRemovedFromLogText()
    {
        var text = new LogEventRedactor().ScrubText("cannot reach amqp://mb-user:s3cret%2B@messages-broker:5672/%2F");
        Assert.DoesNotContain("s3cret", text, StringComparison.Ordinal);
        Assert.Contains("messages-broker", text, StringComparison.Ordinal);
    }

    internal static string[] Failures(MessagingOptions options, bool local, string? broker, string? key) =>
        [.. MessagingOptionsValidator.Failures(options, local, name => name == MessagingOptions.ConnectionVariable ? broker : key)];

    internal static MessagingOptions Settings(
        string api, string contactToken = "contact-token", string consentNotice = "notice-v1", string testRecipient = "") =>
        new()
        {
            Enabled = true,
            EnvironmentPrefix = "metatest",
            ApiBaseUrl = api,
            StatusToken = "status-token",
            ContactToken = contactToken,
            ConsentNotice = consentNotice,
            TestRecipient = testRecipient,
        };

    internal static SankravMessaging Create(IMessageBridgePublisher publisher, HttpClient? http = null) =>
        new(Options.Create(Settings("https://messages.example")), publisher, NullLogger<SankravMessaging>.Instance, http);

    private static CustomerMessage Message() => new()
    {
        MessageId = Guid.NewGuid(),
        PhoneNumber = "+919876543210",
        ConsentReference = "consent-1",
        TransactionReference = "job-1",
        TemplateKey = "job_received",
        Locale = "en-US",
        Revision = 3,
        Category = "UTILITY",
        RequestedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30),
        Body = [new("1", "JC-1042")],
    };

    private static ServiceCollection Wire(IEnumerable<KeyValuePair<string, string?>> messaging)
    {
        var settings = messaging.Append(new("ConnectionStrings:GarageDatabase", "Host=127.0.0.1;Database=unused;Username=u;Password=p"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGarageInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services;
    }

    internal sealed class ScriptedHandler(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        public List<(string Uri, string? Authorization, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = answers[Requests.Count];
            var content = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), content));
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }
}
