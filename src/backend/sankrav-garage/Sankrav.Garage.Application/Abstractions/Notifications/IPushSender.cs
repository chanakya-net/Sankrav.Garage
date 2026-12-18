namespace Sankrav.Garage.Application.Abstractions.Notifications;

/// <summary>What the push service said about one push.</summary>
public enum PushSendOutcome
{
    Sent = 1,

    /// <summary>Rate limited, unavailable, timed out or a network failure: worth trying again later.</summary>
    Transient = 2,

    /// <summary>The token is dead or invalid (FCM UNREGISTERED, NOT_FOUND, invalid registration): drop the binding.</summary>
    TokenInvalid = 3,

    /// <summary>Refused for a reason retrying will not fix (bad configuration, refused credentials).</summary>
    Rejected = 4,
}

/// <summary>
/// One data-only push for one alert to one binding. The payload is exactly
/// <c>{ "type": "staff_alert", "bindingId": …, "alertId": … }</c>: no job number, names, registration, comments,
/// prices, emails or credentials, so a notification on a locked or shared phone reveals nothing by itself.
/// </summary>
public sealed record PushMessage(string Token, Guid BindingId, Guid AlertId)
{
    public const string StaffAlertType = "staff_alert";

    /// <summary>The time the push service may hold the message for an offline phone.</summary>
    public static readonly TimeSpan TimeToLive = TimeSpan.FromHours(1);

    public IReadOnlyDictionary<string, string> Data => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["type"] = StaffAlertType,
        ["bindingId"] = BindingId.ToString("D"),
        ["alertId"] = AlertId.ToString("D"),
    };

    /// <summary>One collapse key per alert, so a phone shows a repeated push for the same alert once.</summary>
    public string CollapseKey => "alert-" + AlertId.ToString("N");

    // The token is a secret: never print it.
    public override string ToString() => nameof(PushMessage);
}

public interface IPushSender
{
    /// <summary>False when no push service is configured; nothing is sent and the dispatcher does not run.</summary>
    bool IsEnabled { get; }

    Task<PushSendOutcome> SendAsync(PushMessage message, CancellationToken cancellationToken);
}
