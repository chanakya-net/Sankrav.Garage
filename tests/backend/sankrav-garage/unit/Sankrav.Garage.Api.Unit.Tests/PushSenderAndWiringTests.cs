using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure;
using Sankrav.Garage.Infrastructure.Notifications.Push;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class PushSenderAndWiringTests
{
    private const string ProjectId = "garage-test";

    [Fact]
    public void DevicesController_EveryActionNeedsASignedInCaller()
    {
        var actions = typeof(DevicesController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .ToArray();

        Assert.Equal(2, actions.Length);
        Assert.All(actions, a => Assert.NotNull(a.GetCustomAttribute<RequireSignedInAttribute>()));
        Assert.All(actions, a => Assert.Null(a.GetCustomAttribute<PublicEndpointAttribute>()));
    }

    [Fact]
    public void Body_IsADataOnlyHighPriorityMessage_WithOneCollapseKeyPerAlert()
    {
        var alert = Guid.NewGuid();
        var binding = Guid.NewGuid();
        using var doc = JsonDocument.Parse(FirebasePushSender.BuildBody(new PushMessage("tok", binding, alert)));
        var message = doc.RootElement.GetProperty("message");

        Assert.Equal(["android", "data", "token"], Names(message));
        Assert.Equal(["alertId", "bindingId", "type"], Names(message.GetProperty("data")));
        var android = message.GetProperty("android");
        Assert.Equal("HIGH", android.GetProperty("priority").GetString());
        Assert.Equal("3600s", android.GetProperty("ttl").GetString());
        Assert.Equal("alert-" + alert.ToString("N"), android.GetProperty("collapse_key").GetString());
    }

    public static TheoryData<HttpStatusCode, string, PushSendOutcome> ProviderAnswers => new()
    {
        { HttpStatusCode.NotFound, Fcm("NOT_FOUND", "UNREGISTERED"), PushSendOutcome.TokenInvalid },
        { HttpStatusCode.BadRequest, Fcm("INVALID_ARGUMENT", message: "Bad registration token"), PushSendOutcome.TokenInvalid },
        { HttpStatusCode.Forbidden, Fcm("PERMISSION_DENIED", "SENDER_ID_MISMATCH"), PushSendOutcome.Rejected },
        { HttpStatusCode.NotFound, "{}", PushSendOutcome.Rejected },
        { HttpStatusCode.NotFound, Fcm("NOT_FOUND", message: "Requested entity was not found."), PushSendOutcome.Rejected },
        { HttpStatusCode.BadRequest, Fcm("INVALID_ARGUMENT", message: "Invalid JSON payload"), PushSendOutcome.Rejected },
        { HttpStatusCode.TooManyRequests, Fcm("RESOURCE_EXHAUSTED", "QUOTA_EXCEEDED"), PushSendOutcome.Transient },
        { HttpStatusCode.ServiceUnavailable, string.Empty, PushSendOutcome.Transient },
        { HttpStatusCode.InternalServerError, "not json", PushSendOutcome.Transient },
        { HttpStatusCode.Unauthorized, "{}", PushSendOutcome.Transient },
        { HttpStatusCode.Forbidden, "{}", PushSendOutcome.Rejected },

        // Bodies of unexpected shapes are read defensively: a permanent 4xx stays Rejected, never becomes Transient.
        { HttpStatusCode.BadRequest, "[]", PushSendOutcome.Rejected },
        { HttpStatusCode.BadRequest, "\"Bad Request\"", PushSendOutcome.Rejected },
        { HttpStatusCode.BadGateway, "\"Bad Gateway\"", PushSendOutcome.Transient },
        { HttpStatusCode.BadRequest, "{\"error\":{\"status\":400,\"message\":[1],\"details\":\"x\"}}", PushSendOutcome.Rejected },
        {
            HttpStatusCode.NotFound,
            "{\"error\":{\"status\":{},\"details\":[1,{\"errorCode\":7},{\"errorCode\":\"UNREGISTERED\"}]}}",
            PushSendOutcome.TokenInvalid
        },
    };

    [Fact]
    public async Task Dispose_LeavesAnInjectedHttpClientUsable()
    {
        using var handler = new ScriptedHandler(HttpStatusCode.OK);
        using var http = new HttpClient(handler, disposeHandler: false);
        CreateSender(http).Dispose();

        using var response = await http.GetAsync(new Uri("https://example.invalid/"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(ProviderAnswers))]
    public void ProviderAnswers_AreClassified(HttpStatusCode status, string body, PushSendOutcome expected) =>
        Assert.Equal(expected, FirebasePushSender.Classify(status, body));

    [Fact]
    public async Task Send_PostsToTheProjectWithABearer_AndMapsTheAnswer()
    {
        using var handler = new ScriptedHandler(HttpStatusCode.OK, HttpStatusCode.NotFound);
        using var http = new HttpClient(handler, disposeHandler: false);
        using var sender = CreateSender(http);
        var message = new PushMessage("device-token", Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(PushSendOutcome.Sent, await sender.SendAsync(message, TestContext.Current.CancellationToken));

        // A bare 404 (no UNREGISTERED code) is a wrong project, not a dead token: the binding is kept.
        Assert.Equal(PushSendOutcome.Rejected, await sender.SendAsync(message, TestContext.Current.CancellationToken));
        var request = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"https://fcm.googleapis.com/v1/projects/{ProjectId}/messages:send", request.Uri);
        Assert.Equal("Bearer access-token", request.Authorization);
    }

    [Fact]
    public async Task Send_WhenTheNetworkFails_IsTransient()
    {
        using var handler = new ScriptedHandler(throws: true);
        using var http = new HttpClient(handler, disposeHandler: false);
        using var sender = CreateSender(http);

        var message = new PushMessage("t", Guid.NewGuid(), Guid.NewGuid());
        var outcome = await sender.SendAsync(message, TestContext.Current.CancellationToken);
        Assert.Equal(PushSendOutcome.Transient, outcome);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(ProjectId, "{}", true)]
    [InlineData(ProjectId, null, false)]
    [InlineData(null, "{}", false)]
    public void HalfAFirebaseConfiguration_IsRefused(string? projectId, string? json, bool valid)
    {
        var options = new PushOptions { Firebase = new FirebasePushOptions { ProjectId = projectId, ServiceAccountJson = json } };
        Assert.Equal(valid, new PushOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void WithoutFirebase_PushIsOff_AndTheDispatcherDoesNotRun()
    {
        var services = Wire([]);

        Assert.Contains(services, d => d.ServiceType == typeof(IPushSender) && d.ImplementationType == typeof(DisabledPushSender));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(PushDispatchWorker));
    }

    [Fact]
    public void WithFirebase_TheSenderAndTheDispatcherAreRegistered()
    {
        var services = Wire(
        [
            new("Push:Firebase:ProjectId", ProjectId),
            new("Push:Firebase:ServiceAccountJson", "{}"),
        ]);

        Assert.Contains(services, d => d.ServiceType == typeof(IPushSender) && d.ImplementationType == typeof(FirebasePushSender));
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(PushDispatchWorker));
    }

    private static ServiceCollection Wire(IEnumerable<KeyValuePair<string, string?>> push)
    {
        var settings = push.Append(new("ConnectionStrings:GarageDatabase", "Host=127.0.0.1;Database=unused;Username=u;Password=p"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddGarageInfrastructure(configuration);
        return services;
    }

    private static FirebasePushSender CreateSender(HttpClient http)
    {
        var options = Options.Create(new PushOptions
        {
            Firebase = new FirebasePushOptions { ProjectId = ProjectId, ServiceAccountJson = "{}" },
        });
        return new FirebasePushSender(
            options,
            NullLogger<FirebasePushSender>.Instance,
            http,
            (_, _) => Task.FromResult("access-token"));
    }

    private static string[] Names(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private static string Fcm(string status, string? errorCode = null, string? message = null) =>
        JsonSerializer.Serialize(new
        {
            error = new
            {
                status,
                message,
                details = errorCode is null ? [] : new object[] { new { errorCode } },
            },
        });

    private sealed class ScriptedHandler(params HttpStatusCode[] answers) : HttpMessageHandler
    {
        private readonly Queue<HttpStatusCode> _answers = new(answers);
        private readonly bool _throws;

        public ScriptedHandler(bool throws)
            : this()
        {
            _throws = throws;
        }

        public List<(HttpMethod Method, string Uri, string? Authorization)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_throws)
            {
                throw new HttpRequestException("network down");
            }

            Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(_answers.Dequeue()) { Content = new StringContent("{}") });
        }
    }
}
