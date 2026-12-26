using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Messages;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Documents.Messages;

/// <summary>
/// One WhatsApp message about a share link: its access code, or the link itself. Every attempt repeats the same
/// message ID and content, so sending twice is harmless. Kept in memory only, like the email with the code.
/// </summary>
public sealed record DispatchDocumentWhatsAppMessage(
    WorkshopScope Scope,
    Guid LinkId,
    CustomerConsent Consent,
    CustomerMessage Message)
{
    /// <summary>Set for the access code. Null for the message with the link.</summary>
    public string? AccessCodeHash { get; init; }

    /// <summary>The same code by email, used when WhatsApp does not take it.</summary>
    public DocumentAccessCodeEmailMessage? Fallback { get; init; }

    public int Attempt { get; init; } = 1;

    public bool IsHandedOver { get; init; }

    public override string ToString() => nameof(DispatchDocumentWhatsAppMessage);
}

/// <summary>Hands the message to Sankrav Messages, then reads its status until WhatsApp took or refused it.</summary>
public sealed partial class DocumentWhatsAppHandler(
    ICustomerMessaging messaging,
    IDocumentPersistence persistence,
    IDocumentAccessCodePrimitives codePrimitives,
    IMessageBus bus,
    TimeProvider timeProvider,
    ILogger<DocumentWhatsAppHandler> logger)
{
    /// <summary>Messages refuses a consent dated later than its own clock. One given moments ago is tried again.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(10);

    private enum Step
    {
        Retry = 1,
        HandedOver = 2,
        Sent = 3,
        Failed = 4,
    }

    public async Task Handle(DispatchDocumentWhatsAppMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var step = await TryAsync(command, cancellationToken);
        if (step == Step.Sent)
        {
            await RecordSentAsync(command, cancellationToken);
            return;
        }

        var delays = codePrimitives.EmailRetryDelays;
        if (step == Step.Failed || command.Attempt > delays.Count)
        {
            LogNotSent(logger, command.Message.TemplateKey, command.Message.MessageId);
            await GiveUpAsync(command, cancellationToken);
            return;
        }

        var next = command with
        {
            Attempt = command.Attempt + 1,
            IsHandedOver = command.IsHandedOver || step == Step.HandedOver,
        };
        await bus.ScheduleAsync(next, delays[command.Attempt - 1]);
    }

    private async Task<Step> TryAsync(DispatchDocumentWhatsAppMessage command, CancellationToken cancellationToken)
    {
        try
        {
            return command.IsHandedOver
                ? await ReadStatusAsync(command.Message.MessageId, cancellationToken)
                : await SendAsync(command, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogAttemptFailed(logger, command.Message.TemplateKey, command.Attempt, ex.GetType().Name);
            return Step.Retry;
        }
    }

    private async Task<Step> SendAsync(DispatchDocumentWhatsAppMessage command, CancellationToken cancellationToken)
    {
        var registered = await messaging.RegisterConsentAsync(command.Consent, cancellationToken);
        if (registered != ConsentOutcome.Registered)
        {
            var isRecent = timeProvider.GetUtcNow() - command.Consent.AnsweredAt <= ClockTolerance;
            return registered == ConsentOutcome.Rejected && !isRecent ? Step.Failed : Step.Retry;
        }

        return await messaging.SendAsync(command.Message, cancellationToken) switch
        {
            CustomerMessageOutcome.Queued => Step.HandedOver,
            CustomerMessageOutcome.Unavailable => Step.Retry,
            _ => Step.Failed,
        };
    }

    private async Task<Step> ReadStatusAsync(Guid messageId, CancellationToken cancellationToken)
    {
        var delivery = await messaging.GetStatusAsync(messageId, cancellationToken);
        return (delivery is null ? null : MessageDelivery.ToStatus(delivery)) switch
        {
            JobMessageStatus.Sent or JobMessageStatus.Delivered or JobMessageStatus.Read => Step.Sent,
            JobMessageStatus.Failed => Step.Failed,
            _ => Step.Retry,
        };
    }

    private Task RecordSentAsync(DispatchDocumentWhatsAppMessage command, CancellationToken cancellationToken) =>
        command.AccessCodeHash is { } hash
            ? persistence.RecordCodeEmailResultAsync(
                command.Scope.WorkshopId, command.LinkId, hash, succeeded: true, timeProvider.GetUtcNow(), cancellationToken)
            : persistence.RecordLinkSharedAsync(
                command.Scope, command.LinkId, "whatsapp", timeProvider.GetUtcNow(), cancellationToken);

    private async Task GiveUpAsync(DispatchDocumentWhatsAppMessage command, CancellationToken cancellationToken)
    {
        if (command.AccessCodeHash is not { } hash)
        {
            // Staff still have the link and can share it themselves.
            return;
        }

        var workshopId = command.Scope.WorkshopId;
        var now = timeProvider.GetUtcNow();
        if (command.Fallback is { } email
            && await persistence.FallBackToEmailAsync(workshopId, command.LinkId, hash, now, cancellationToken))
        {
            await bus.PublishAsync(new DispatchDocumentAccessCodeEmailMessage(workshopId, command.LinkId, hash, email));
            return;
        }

        await persistence.RecordCodeEmailResultAsync(
            workshopId, command.LinkId, hash, succeeded: false, now, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "WhatsApp message {TemplateKey} attempt {Attempt} failed ({ExceptionType}).")]
    private static partial void LogAttemptFailed(ILogger logger, string templateKey, int attempt, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "WhatsApp message {TemplateKey} ({MessageId}) was not sent.")]
    private static partial void LogNotSent(ILogger logger, string templateKey, Guid messageId);
}
