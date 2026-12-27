using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Messages;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Approvals.Messages;

/// <summary>The private approval link by WhatsApp. Kept in memory only, like the email with the same link.</summary>
public sealed record DispatchApprovalWhatsAppMessage(
    Guid WorkshopId,
    Guid RequestId,
    string ExpectedTokenHash,
    CustomerConsent Consent,
    CustomerMessage Message)
{
    /// <summary>The same link by email, used when WhatsApp does not take it. Null without an email address.</summary>
    public ApprovalRequestEmailMessage? Fallback { get; init; }

    public int Attempt { get; init; } = 1;

    public bool IsHandedOver { get; init; }

    /// <summary>An attempt ended without a confirmation, so only the status tells whether the customer gets it.</summary>
    public bool MayHaveLeft { get; init; }

    /// <summary>WhatsApp took it and staff see it as sent. It can still fail on the way to the phone.</summary>
    public bool IsSent { get; init; }

    public override string ToString() => nameof(DispatchApprovalWhatsAppMessage);
}

/// <summary>Hands the message to Sankrav Messages, then reads its status until it arrived, failed or expired.</summary>
public sealed partial class ApprovalWhatsAppHandler(
    ICustomerMessaging messaging,
    IApprovalPersistence persistence,
    IDocumentAccessCodePrimitives retryPolicy,
    IMessageBus bus,
    TimeProvider timeProvider,
    ILogger<ApprovalWhatsAppHandler> logger)
{
    public async Task Handle(DispatchApprovalWhatsAppMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var earlier = !command.IsHandedOver && command.Attempt > 1 ? await FindEarlierAsync(command, cancellationToken) : null;
        if (earlier is not null)
        {
            command = command with { IsHandedOver = true };
        }

        if (!command.IsHandedOver && timeProvider.GetUtcNow() >= command.Message.ExpiresAt)
        {
            await GiveUpAsync(command, cancellationToken);
            return;
        }

        if (!command.IsHandedOver && await CheckAsync(command, cancellationToken) is var state && state != ApprovalLinkState.Current)
        {
            if (command.MayHaveLeft && state == ApprovalLinkState.ContactChanged)
            {
                await RepeatAsync(command);
                return;
            }

            await DropAsync(command, state, cancellationToken);
            return;
        }

        await ContinueAsync(
            command,
            earlier is null ? await TryAsync(command, cancellationToken) : DirectWhatsApp.ToStep(earlier),
            cancellationToken);
    }

    private async Task ContinueAsync(
        DispatchApprovalWhatsAppMessage command,
        DirectWhatsAppStep step,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (step is DirectWhatsAppStep.Sent or DirectWhatsAppStep.Delivered)
        {
            await FollowSentAsync(command, step, cancellationToken);
        }
        else if (step == DirectWhatsAppStep.NotCurrent)
        {
            var state = await CheckAsync(command, cancellationToken);
            await (command.MayHaveLeft && state != ApprovalLinkState.Superseded && now < command.Message.ExpiresAt
                ? RepeatAsync(command)
                : DropAsync(command, state, cancellationToken));
        }
        else if (step == DirectWhatsAppStep.HandedOver)
        {
            await bus.ScheduleAsync(command with { Attempt = 1, IsHandedOver = true }, NextDelay(1, now, command));
        }
        else if (now >= command.Message.ExpiresAt
            || (step == DirectWhatsAppStep.Failed && (command.IsHandedOver || !command.MayHaveLeft)))
        {
            // A message that WhatsApp took and never reported on is no failure.
            if (!command.IsSent || step == DirectWhatsAppStep.Failed)
            {
                LogNotSent(logger, command.Message.MessageId);
                await GiveUpAsync(command, cancellationToken);
            }
        }
        else
        {
            // Unclear is not refused, and a later refusal says nothing about an earlier attempt: until the message
            // expires, WhatsApp may still deliver it.
            await RepeatAsync(command with { MayHaveLeft = command.MayHaveLeft || step == DirectWhatsAppStep.Unclear });
        }
    }

    private async Task FollowSentAsync(
        DispatchApprovalWhatsAppMessage command,
        DirectWhatsAppStep step,
        CancellationToken cancellationToken)
    {
        if (!command.IsSent)
        {
            await RecordAsync(command, succeeded: true, cancellationToken);
        }

        if (step == DirectWhatsAppStep.Sent && timeProvider.GetUtcNow() < command.Message.ExpiresAt)
        {
            await RepeatAsync(command with { IsSent = true });
        }
    }

    private async Task RepeatAsync(DispatchApprovalWhatsAppMessage command) =>
        await bus.ScheduleAsync(
            command with { Attempt = command.Attempt + 1 }, NextDelay(command.Attempt, timeProvider.GetUtcNow(), command));

    /// <summary>The usual delays, and the last attempt right after the message expired.</summary>
    private TimeSpan NextDelay(int attempt, DateTimeOffset now, DispatchApprovalWhatsAppMessage command)
    {
        var delays = retryPolicy.EmailRetryDelays;
        var delay = delays.Count > 0 ? delays[Math.Min(attempt, delays.Count) - 1] : TimeSpan.FromMinutes(1);
        var untilExpired = command.Message.ExpiresAt - now + TimeSpan.FromSeconds(1);
        return TimeSpan.FromSeconds(Math.Max(1, Math.Min(delay.TotalSeconds, untilExpired.TotalSeconds)));
    }

    /// <summary>Messages may have taken an earlier attempt although its confirmation was lost.</summary>
    private async Task<MessageDeliveryStatus?> FindEarlierAsync(
        DispatchApprovalWhatsAppMessage command,
        CancellationToken cancellationToken)
    {
        try
        {
            return await messaging.GetStatusAsync(command.Message.MessageId, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogAttemptFailed(logger, command.Attempt, ex.GetType().Name);
            return null;
        }
    }

    private Task<ApprovalLinkState> CheckAsync(DispatchApprovalWhatsAppMessage command, CancellationToken cancellationToken) =>
        persistence.CheckLinkAsync(LinkOf(command), timeProvider.GetUtcNow(), cancellationToken);

    private static ApprovalLinkCheck LinkOf(DispatchApprovalWhatsAppMessage command) =>
        new(command.WorkshopId,
            command.RequestId,
            command.ExpectedTokenHash,
            command.Message.ConsentReference,
            command.Message.PhoneNumber);

    /// <summary>A link that another one replaced ends here. One the customer no longer wants by WhatsApp may go by email.</summary>
    private Task DropAsync(DispatchApprovalWhatsAppMessage command, ApprovalLinkState state, CancellationToken cancellationToken) =>
        state == ApprovalLinkState.Superseded ? Task.CompletedTask : GiveUpAsync(command, cancellationToken);

    private async Task<DirectWhatsAppStep> TryAsync(DispatchApprovalWhatsAppMessage command, CancellationToken cancellationToken)
    {
        try
        {
            return command.IsHandedOver
                ? await DirectWhatsApp.ReadStatusAsync(messaging, command.Message.MessageId, cancellationToken)
                : await DirectWhatsApp.SendAsync(
                    messaging,
                    command.Consent,
                    command.Message,
                    timeProvider.GetUtcNow(),
                    cancellationToken,
                    async () => await CheckAsync(command, cancellationToken) == ApprovalLinkState.Current
                        && timeProvider.GetUtcNow() < command.Message.ExpiresAt);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogAttemptFailed(logger, command.Attempt, ex.GetType().Name);
            return DirectWhatsAppStep.Retry;
        }
    }

    private async Task GiveUpAsync(DispatchApprovalWhatsAppMessage command, CancellationToken cancellationToken)
    {
        if (command.Fallback is { } email
            && await persistence.FallBackToEmailAsync(
                command.WorkshopId, command.RequestId, command.ExpectedTokenHash, timeProvider.GetUtcNow(), cancellationToken))
        {
            await bus.PublishAsync(new DispatchApprovalRequestEmailMessage(
                command.WorkshopId, command.RequestId, command.ExpectedTokenHash, email));
            return;
        }

        await RecordAsync(command, succeeded: false, cancellationToken);
    }

    private Task RecordAsync(DispatchApprovalWhatsAppMessage command, bool succeeded, CancellationToken cancellationToken) =>
        persistence.RecordEmailResultAsync(
            command.WorkshopId,
            command.RequestId,
            command.ExpectedTokenHash,
            succeeded,
            timeProvider.GetUtcNow(),
            cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Estimate message attempt {Attempt} failed ({ExceptionType}).")]
    private static partial void LogAttemptFailed(ILogger logger, int attempt, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Estimate message ({MessageId}) was not sent by WhatsApp.")]
    private static partial void LogNotSent(ILogger logger, Guid messageId);
}
