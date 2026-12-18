namespace Sankrav.Garage.Domain.Enums;

/// <summary>Where one push for one alert to one device binding stands.</summary>
public enum PushDeliveryStatus
{
    /// <summary>Waiting for its first attempt or for a retry after a transient failure.</summary>
    Pending = 1,

    /// <summary>Handed to the push service. Never attempted again, so a crash mid-send cannot send it twice.</summary>
    Sending = 2,

    Sent = 3,

    /// <summary>Checked at send time and not allowed (member, binding, session or job visibility changed).</summary>
    Suppressed = 4,

    /// <summary>Given up: the device token is dead, the push service refused it, or the retries ran out.</summary>
    Failed = 5,
}
