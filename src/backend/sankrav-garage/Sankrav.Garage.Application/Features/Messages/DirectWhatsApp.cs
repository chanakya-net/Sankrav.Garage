using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Messages;

public enum DirectWhatsAppStep
{
    Retry = 1,

    /// <summary>Sankrav Messages has it. Its status is read next.</summary>
    HandedOver = 2,

    /// <summary>WhatsApp took it.</summary>
    Sent = 3,

    Failed = 4,

    /// <summary>The caller's last check said that it must not go any more. Nothing was sent.</summary>
    NotCurrent = 5,

    /// <summary>It was offered to Sankrav Messages without a confirmation, so it may have left.</summary>
    Unclear = 6,

    /// <summary>The customer's phone has it, so nothing can go wrong any more.</summary>
    Delivered = 7,
}

/// <summary>
/// One attempt at a message that holds a secret (an access code or a private link), so it is kept in memory only and
/// never in job_messages. Every attempt repeats the same message ID and content, so sending twice is harmless.
/// </summary>
public static class DirectWhatsApp
{
    /// <summary>Messages refuses a consent dated later than its own clock. One given moments ago is tried again.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(10);

    public static async Task<DirectWhatsAppStep> SendAsync(
        ICustomerMessaging messaging,
        CustomerConsent consent,
        CustomerMessage message,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        Func<Task<bool>>? isStillCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(messaging);
        ArgumentNullException.ThrowIfNull(consent);
        var registered = await messaging.RegisterConsentAsync(consent, cancellationToken);
        if (registered != ConsentOutcome.Registered)
        {
            var isRecent = now - consent.AnsweredAt <= ClockTolerance;
            return registered == ConsentOutcome.Rejected && !isRecent ? DirectWhatsAppStep.Failed : DirectWhatsAppStep.Retry;
        }

        // Registering can take a while, so this is asked last.
        if (isStillCurrent is not null && !await isStillCurrent())
        {
            return DirectWhatsAppStep.NotCurrent;
        }

        return await messaging.SendAsync(message, cancellationToken) switch
        {
            CustomerMessageOutcome.Queued => DirectWhatsAppStep.HandedOver,
            CustomerMessageOutcome.Unavailable => DirectWhatsAppStep.Unclear,
            _ => DirectWhatsAppStep.Failed,
        };
    }

    public static async Task<DirectWhatsAppStep> ReadStatusAsync(
        ICustomerMessaging messaging,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messaging);
        return ToStep(await messaging.GetStatusAsync(messageId, cancellationToken));
    }

    public static DirectWhatsAppStep ToStep(MessageDeliveryStatus? delivery) =>
        (delivery is null ? null : MessageDelivery.ToStatus(delivery)) switch
        {
            JobMessageStatus.Sent => DirectWhatsAppStep.Sent,
            JobMessageStatus.Delivered or JobMessageStatus.Read => DirectWhatsAppStep.Delivered,
            JobMessageStatus.Failed => DirectWhatsAppStep.Failed,
            _ => DirectWhatsAppStep.Retry,
        };
}
