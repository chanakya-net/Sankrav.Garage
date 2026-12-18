using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Infrastructure.Notifications.Push;

/// <summary>
/// Sends one data-only FCM HTTP v1 message per push, with Android priority HIGH, a one-hour TTL and one collapse key
/// per alert. Answers are classified without reading provider text into logs; the token is never logged.
/// </summary>
public sealed partial class FirebasePushSender : IPushSender, IDisposable
{
    private const string MessagingScope = "https://www.googleapis.com/auth/firebase.messaging";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly SocketsHttpHandler? _ownedHandler;
    private readonly HttpClient _http;
    private readonly Func<bool, CancellationToken, Task<string>> _accessToken;
    private readonly Uri _endpoint;
    private readonly ILogger<FirebasePushSender> _logger;

    // Set by a 401: the cached access token was refused, so the next send fetches a new one even if not yet stale.
    private int _refreshAccessToken;

    public FirebasePushSender(IOptions<PushOptions> options, ILogger<FirebasePushSender> logger)
        : this(options, logger, null, null)
    {
    }

    internal FirebasePushSender(
        IOptions<PushOptions> options,
        ILogger<FirebasePushSender> logger,
        HttpClient? http,
        Func<bool, CancellationToken, Task<string>>? accessToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var firebase = options.Value.Firebase;
        if (!firebase.IsComplete)
        {
            throw new InvalidOperationException("Push:Firebase is not configured.");
        }

        if (http is null)
        {
            // Owned here and disposed with the sender (a singleton); pooled connections are renewed for DNS changes.
            _ownedHandler = new SocketsHttpHandler();
            _ownedHandler.PooledConnectionLifetime = TimeSpan.FromMinutes(5);
            _http = new HttpClient(_ownedHandler, disposeHandler: false);
            _http.Timeout = RequestTimeout;
        }
        else
        {
            _http = http;
        }

        _logger = logger;
        _endpoint = new Uri($"https://fcm.googleapis.com/v1/projects/{Uri.EscapeDataString(firebase.ProjectId!.Trim())}/messages:send");
        _accessToken = accessToken ?? CreateTokenSource(firebase);
    }

    public bool IsEnabled => true;

    public async Task<PushSendOutcome> SendAsync(PushMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            var bearer = await AccessTokenAsync(cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(BuildBody(message), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                LogSent(_logger, message.AlertId, message.BindingId);
                return PushSendOutcome.Sent;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var outcome = Classify(response.StatusCode, body);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                Volatile.Write(ref _refreshAccessToken, 1);
            }

            LogRefused(_logger, (int)response.StatusCode, outcome);
            return outcome;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException or IOException
            && !cancellationToken.IsCancellationRequested)
        {
            LogTransportFailure(_logger, ex.GetType().Name);
            return PushSendOutcome.Transient;
        }
    }

    /// <summary>
    /// The bearer, fetched under the same 10 s limit as the request itself; refreshed after a 401. The refresh mark is
    /// cleared only once a new token was obtained, so a failed refresh is tried again.
    /// </summary>
    private async Task<string> AccessTokenAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        var refresh = Volatile.Read(ref _refreshAccessToken) == 1;
        var bearer = await _accessToken(refresh, timeout.Token);
        if (refresh)
        {
            Volatile.Write(ref _refreshAccessToken, 0);
        }

        return bearer;
    }

    public void Dispose()
    {
        // Only what this sender created: an injected HttpClient belongs to its caller.
        if (_ownedHandler is not null)
        {
            _http.Dispose();
            _ownedHandler.Dispose();
        }
    }

    /// <summary>The whole FCM request: a data-only message, nothing else.</summary>
    internal static string BuildBody(PushMessage message)
    {
        var data = new JsonObject();
        foreach (var pair in message.Data)
        {
            data[pair.Key] = pair.Value;
        }

        var root = new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["token"] = message.Token,
                ["data"] = data,
                ["android"] = new JsonObject
                {
                    ["priority"] = "HIGH",
                    ["ttl"] = $"{(long)PushMessage.TimeToLive.TotalSeconds}s",
                    ["collapse_key"] = message.CollapseKey,
                },
            },
        };
        return root.ToJsonString();
    }

    /// <summary>
    /// Only an answer about the token itself drops the binding: FCM's UNREGISTERED error code, or INVALID_ARGUMENT
    /// naming the registration token. A bare 404 / NOT_FOUND (a wrong project ID) or SENDER_ID_MISMATCH (credentials
    /// for another project) is the server's misconfiguration and would otherwise delete every binding: it is Rejected.
    /// 408, 429 and 5xx (and 401, an access token the next attempt refreshes): try again later. Anything else: give up.
    /// </summary>
    internal static PushSendOutcome Classify(HttpStatusCode status, string body)
    {
        var (errorStatus, errorCode, mentionsToken) = ReadError(body);
        if (errorCode == "UNREGISTERED"
            || (errorCode is "INVALID_ARGUMENT" or null && errorStatus == "INVALID_ARGUMENT" && mentionsToken))
        {
            return PushSendOutcome.TokenInvalid;
        }

        var code = (int)status;
        return code is 401 or 408 or 429 || code >= 500 ? PushSendOutcome.Transient : PushSendOutcome.Rejected;
    }

    private static (string? Status, string? ErrorCode, bool MentionsToken) ReadError(string body)
    {
        try
        {
            // Any shape is possible from a proxy or an outage page ([], "Bad Gateway", numbers): read only what has
            // the expected kind, never throw past the JsonException catch.
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("error", out var error)
                || error.ValueKind != JsonValueKind.Object)
            {
                return (null, null, false);
            }

            var status = StringProperty(error, "status");
            var message = StringProperty(error, "message");
            var mentionsToken = message?.Contains("registration token", StringComparison.OrdinalIgnoreCase) == true;
            return (status, FcmErrorCode(error), mentionsToken);
        }
        catch (JsonException)
        {
            return (null, null, false);
        }
    }

    private static string? FcmErrorCode(JsonElement error)
    {
        if (!error.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return details.EnumerateArray()
            .Where(d => d.ValueKind == JsonValueKind.Object)
            .Select(d => StringProperty(d, "errorCode"))
            .FirstOrDefault(code => code is not null);
    }

    private static string? StringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Func<bool, CancellationToken, Task<string>> CreateTokenSource(FirebasePushOptions firebase)
    {
        var serviceAccount = string.IsNullOrWhiteSpace(firebase.ServiceAccountJson)
            ? CredentialFactory.FromFile<ServiceAccountCredential>(firebase.ServiceAccountFile!.Trim())
            : CredentialFactory.FromJson<ServiceAccountCredential>(firebase.ServiceAccountJson);
        var scoped = serviceAccount.ToGoogleCredential().CreateScoped(MessagingScope);
        ITokenAccess credential = scoped;
        var refreshable = scoped.UnderlyingCredential as ServiceCredential;

        // The library caches the access token and refreshes it before it expires; after a 401 it is asked for a new
        // one at once (the cached one was refused, e.g. a revoked key or a clock skew).
        return async (refresh, cancellationToken) =>
        {
            if (refresh && refreshable is not null)
            {
                await refreshable.RequestAccessTokenAsync(cancellationToken);
            }

            return await credential.GetAccessTokenForRequestAsync(cancellationToken: cancellationToken);
        };
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Push sent for alert {AlertId} to binding {BindingId}.")]
    private static partial void LogSent(ILogger logger, Guid alertId, Guid bindingId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push service answered {HttpStatus}; treated as {Outcome}.")]
    private static partial void LogRefused(ILogger logger, int httpStatus, PushSendOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push service unreachable ({ExceptionType}); will retry.")]
    private static partial void LogTransportFailure(ILogger logger, string exceptionType);
}
