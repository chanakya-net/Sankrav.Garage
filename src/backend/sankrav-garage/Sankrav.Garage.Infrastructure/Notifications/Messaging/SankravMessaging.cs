using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using Google.Protobuf.WellKnownTypes;
using MessageBridge.Contracts.V2;
using MessageBridge.Publisher;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client.Exceptions;
using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>
/// Sends through the Messages broker and reads templates and status from its HTTPS API. The publisher package encrypts
/// each message for Garage's own route. Phone numbers, values and credentials are never logged.
/// </summary>
public sealed partial class SankravMessaging : ICustomerMessaging, IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly SocketsHttpHandler? _ownedHandler;
    private readonly HttpClient _http;
    private readonly MessagingOptions _options;
    private readonly IMessageBridgePublisher _publisher;
    private readonly ILogger<SankravMessaging> _logger;

    public SankravMessaging(
        IOptions<MessagingOptions> options, IMessageBridgePublisher publisher, ILogger<SankravMessaging> logger)
        : this(options, publisher, logger, null)
    {
    }

    internal SankravMessaging(
        IOptions<MessagingOptions> options,
        IMessageBridgePublisher publisher,
        ILogger<SankravMessaging> logger,
        HttpClient? http)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _publisher = publisher;
        _logger = logger;
        if (http is null)
        {
            // Owned here and disposed with this singleton; pooled connections are renewed for DNS changes.
            _ownedHandler = new SocketsHttpHandler();
            _ownedHandler.PooledConnectionLifetime = TimeSpan.FromMinutes(5);
            _ownedHandler.AllowAutoRedirect = false;
            TrustPrivateAuthority(_ownedHandler, _options.CaCertificateFile);
            _http = new HttpClient(_ownedHandler, disposeHandler: false);
            _http.Timeout = RequestTimeout;
        }
        else
        {
            _http = http;
        }
    }

    public bool IsEnabled => true;

    public async Task<CustomerMessageOutcome> SendAsync(CustomerMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            var result = await _publisher.PublishUtilityAsync(ToCommand(message, _options.ApplicationId), cancellationToken);
            if (!result.IsError)
            {
                return CustomerMessageOutcome.Queued;
            }

            LogRefused(_logger, message.MessageId, result.FirstError.Code);
            return CustomerMessageOutcome.Rejected;
        }
        catch (Exception ex) when (IsTransportFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            LogUnavailable(_logger, message.MessageId, ex.GetType().Name);
            return CustomerMessageOutcome.Unavailable;
        }
    }

    public async Task<IReadOnlyList<MessageTemplate>> GetTemplatesAsync(CancellationToken cancellationToken)
    {
        using var response = await GetAsync("product/manifest", cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<MessageTemplate>>(cancellationToken) ?? [];
    }

    public async Task<MessageDeliveryStatus?> GetStatusAsync(Guid messageId, CancellationToken cancellationToken)
    {
        using var response = await GetAsync($"product/messages/{messageId:N}/status", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<MessageDeliveryStatus>(cancellationToken);
    }

    public void Dispose()
    {
        // Only what this class created: an injected HttpClient belongs to its caller.
        if (_ownedHandler is not null)
        {
            _http.Dispose();
            _ownedHandler.Dispose();
        }
    }

    /// <summary>Failures of the connection rather than of the message. An unreachable broker is an IOException.</summary>
    internal static bool IsTransportFailure(Exception ex) =>
        ex is RabbitMQClientException or IOException or TimeoutException or OperationCanceledException;

    internal static SendUtilityCommand ToCommand(CustomerMessage message, string applicationId)
    {
        var id = message.MessageId.ToString("N");
        var command = new SendUtilityCommand
        {
            ApplicationId = applicationId,
            ApplicationOnly = true,
            MessageId = id,
            CorrelationId = id,
            TransactionRef = message.TransactionReference,
            ConsentRef = message.ConsentReference,
            PhoneNumber = message.PhoneNumber,
            TemplateId = message.TemplateKey,
            LanguageCode = message.Locale,
            TemplateRevision = message.Revision,
            TemplateCategory = message.Category,
            RequestedAtUtc = Timestamp.FromDateTimeOffset(message.RequestedAt),
            ExpiresAtUtc = Timestamp.FromDateTimeOffset(message.ExpiresAt),
        };
        command.HeaderParameters.AddRange(message.Header.Select(f => new ComponentValue { Name = f.Name, Value = f.Value }));
        command.BodyParameters.AddRange(message.Body.Select(f => new ComponentValue { Name = f.Name, Value = f.Value }));
        command.Buttons.AddRange(
            message.Buttons.Select(b => new ButtonValue { Index = b.Index, Type = b.Type, Value = b.Value }));
        return command;
    }

    private async Task<HttpResponseMessage> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(_options.ApiBaseUrl), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.StatusToken);
        return await _http.SendAsync(request, cancellationToken);
    }

    // The host name is still checked. A private authority publishes no revocation list.
    private static void TrustPrivateAuthority(SocketsHttpHandler handler, string file)
    {
        if (file.Length == 0)
        {
            return;
        }

        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
        };
        policy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificateFromFile(file));
        handler.SslOptions.CertificateChainPolicy = policy;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Customer message {MessageId} is not valid ({Reason}).")]
    private static partial void LogRefused(ILogger logger, Guid messageId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Customer message {MessageId} was not confirmed ({ExceptionType}).")]
    private static partial void LogUnavailable(ILogger logger, Guid messageId, string exceptionType);
}
