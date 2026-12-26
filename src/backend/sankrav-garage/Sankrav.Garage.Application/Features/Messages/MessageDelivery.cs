using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Messages;

public static class MessageDelivery
{
    /// <summary>
    /// Null for a state that says nothing new: Messages still has it. Conflicting reports never count as a failure,
    /// because staff could then send the message twice. A delivery receipt still proves that it arrived.
    /// </summary>
    public static JobMessageStatus? ToStatus(MessageDeliveryStatus delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return delivery.State switch
        {
            "Delivered" => JobMessageStatus.Delivered,
            "Read" => JobMessageStatus.Read,
            "Unknown" => JobMessageStatus.Unconfirmed,
            _ when delivery.Conflict => JobMessageStatus.Unconfirmed,
            "Accepted" or "Simulated" or "Sent" => JobMessageStatus.Sent,
            "Failed" or "Rejected" or "Suppressed" or "Expired" => JobMessageStatus.Failed,
            _ => null,
        };
    }
}
