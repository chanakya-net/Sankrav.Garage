using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Notifications.Push;
using Sankrav.Garage.Infrastructure.Observability;
using Serilog.Events;
using Serilog.Parsing;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>Push sender access tokens, the dispatch worker's failure handling, and redaction of Firebase secrets.</summary>
public sealed class PushHardeningTests
{
    [Fact]
    public async Task A401_MakesTheNextSendFetchANewAccessToken_Once()
    {
        var refreshes = new List<bool>();
        using var handler = new AnswerHandler(HttpStatusCode.Unauthorized, HttpStatusCode.OK, HttpStatusCode.OK);
        using var http = new HttpClient(handler, disposeHandler: false);
        var options = Options.Create(new PushOptions
        {
            Firebase = new FirebasePushOptions { ProjectId = "garage-test", ServiceAccountJson = "{}" },
        });
        using var sender = new FirebasePushSender(
            options,
            NullLogger<FirebasePushSender>.Instance,
            http,
            (refresh, _) =>
            {
                refreshes.Add(refresh);
                return Task.FromResult("access-token");
            });
        var message = new PushMessage("device-token", Guid.NewGuid(), Guid.NewGuid());
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(PushSendOutcome.Transient, await sender.SendAsync(message, ct));
        Assert.Equal(PushSendOutcome.Sent, await sender.SendAsync(message, ct));
        Assert.Equal(PushSendOutcome.Sent, await sender.SendAsync(message, ct));
        Assert.Equal([false, true, false], refreshes);
    }

    [Fact]
    public async Task AnAccessTokenFetchThatFails_IsTransient_AndNeverThrown()
    {
        using var handler = new AnswerHandler(HttpStatusCode.OK);
        using var http = new HttpClient(handler, disposeHandler: false);
        var options = Options.Create(new PushOptions
        {
            Firebase = new FirebasePushOptions { ProjectId = "garage-test", ServiceAccountJson = "{}" },
        });
        using var sender = new FirebasePushSender(
            options,
            NullLogger<FirebasePushSender>.Instance,
            http,
            (_, _) => Task.FromException<string>(new OperationCanceledException("token fetch timed out")));

        var outcome = await sender.SendAsync(
            new PushMessage("device-token", Guid.NewGuid(), Guid.NewGuid()),
            TestContext.Current.CancellationToken);

        Assert.Equal(PushSendOutcome.Transient, outcome);
    }

    [Fact]
    public async Task TheWorker_KeepsRunning_WhenARunIsCancelledByAnythingButShutdown()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddScoped<PushDispatchStore>(_ =>
        {
            Interlocked.Increment(ref calls);
            throw new OperationCanceledException("a timeout inside the run");
        });
        await using var provider = services.BuildServiceProvider();
        var dispatcher = new PushDispatcher(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new DisabledPushSender(),
            TimeProvider.System,
            NullLogger<PushDispatcher>.Instance);
        using var worker = new PushDispatchWorker(
            dispatcher,
            Options.Create(new PushOptions { PollIntervalSeconds = 1 }),
            NullLogger<PushDispatchWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(1500), TestContext.Current.CancellationToken);

        Assert.False(worker.ExecuteTask!.IsCompleted);
        Assert.True(Volatile.Read(ref calls) >= 2);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void FirebaseServiceAccountSecrets_AreMaskedInLogs()
    {
        const string Pem = "-----BEGIN PRIVATE KEY-----\nMIIEv\n-----END PRIVATE KEY-----\n";
        var redactor = new LogEventRedactor();
        var options = new StructureValue(
        [
            new LogEventProperty("ProjectId", new ScalarValue("garage-test")),
            new LogEventProperty("ServiceAccountJson", new ScalarValue("{\"private_key\": \"" + Pem + "\"}")),
        ]);
        var logEvent = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Warning,
            exception: null,
            new MessageTemplateParser().Parse("Push options {@Options}; raw {Raw}"),
            [
                new LogEventProperty("Options", options),
                new LogEventProperty("Raw", new ScalarValue("key " + Pem + " tail")),
            ]);

        var redacted = redactor.Redact(logEvent);
        var structure = Assert.IsType<StructureValue>(redacted.Properties["Options"]);
        var json = structure.Properties.Single(p => p.Name == "ServiceAccountJson").Value;

        Assert.Equal(LogEventRedactor.MaskedSentinel, Assert.IsType<ScalarValue>(json).Value);
        Assert.Equal("garage-test", Assert.IsType<ScalarValue>(structure.Properties.Single(p => p.Name == "ProjectId").Value).Value);
        var raw = (string)Assert.IsType<ScalarValue>(redacted.Properties["Raw"]).Value!;
        Assert.DoesNotContain("MIIEv", raw, StringComparison.Ordinal);
        Assert.Contains(LogEventRedactor.MaskedSentinel, raw, StringComparison.Ordinal);
    }

    private sealed class AnswerHandler(params HttpStatusCode[] answers) : HttpMessageHandler
    {
        private readonly Queue<HttpStatusCode> _answers = new(answers);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(_answers.Dequeue()) { Content = new StringContent("{}") });
    }
}
