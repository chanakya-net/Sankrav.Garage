using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Approvals.Messages;

/// <summary>Queued on the local customer-emails queue so the send button never waits on the mail server.</summary>
public sealed record DispatchApprovalRequestEmailMessage(
    Guid WorkshopId,
    Guid RequestId,
    string ExpectedTokenHash,
    ApprovalRequestEmailMessage Email,
    int Attempt = 1)
{
    public override string ToString() => nameof(DispatchApprovalRequestEmailMessage);
}

public sealed record DispatchApprovalDecisionEmailMessage(ApprovalDecisionEmailMessage Email, int Attempt = 1)
{
    public override string ToString() => nameof(DispatchApprovalDecisionEmailMessage);
}

public sealed partial class ApprovalDispatchHandler(
    IAuthEmailSender emailSender,
    IApprovalPersistence persistence,
    IDocumentAccessCodePrimitives retryPolicy,
    IMessageBus bus,
    TimeProvider timeProvider,
    ILogger<ApprovalDispatchHandler> logger)
{
    public async Task Handle(DispatchApprovalRequestEmailMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var delays = retryPolicy.EmailRetryDelays;
        try
        {
            // The request or the address may have changed since the email was queued or last tried.
            var state = await persistence.CheckEmailLinkAsync(
                command.WorkshopId,
                command.RequestId,
                command.ExpectedTokenHash,
                command.Email.RecipientEmail,
                timeProvider.GetUtcNow(),
                cancellationToken);
            if (state == ApprovalLinkState.Superseded)
            {
                return;
            }

            if (state == ApprovalLinkState.ContactChanged)
            {
                await RecordAsync(command, succeeded: false, cancellationToken);
                return;
            }

            await emailSender.SendApprovalRequestAsync(command.Email, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogAttemptFailed(logger, "approval-request", command.Attempt, ex.GetType().Name);
            if (command.Attempt <= delays.Count)
            {
                await bus.ScheduleAsync(command with { Attempt = command.Attempt + 1 }, delays[command.Attempt - 1]);
                return;
            }

            await RecordAsync(command, succeeded: false, cancellationToken);
            return;
        }

        await RecordAsync(command, succeeded: true, cancellationToken);
    }

    public async Task Handle(DispatchApprovalDecisionEmailMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var delays = retryPolicy.EmailRetryDelays;
        try
        {
            await emailSender.SendApprovalDecisionAsync(command.Email, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogAttemptFailed(logger, "approval-decision", command.Attempt, ex.GetType().Name);
            if (command.Attempt <= delays.Count)
            {
                await bus.ScheduleAsync(command with { Attempt = command.Attempt + 1 }, delays[command.Attempt - 1]);
            }
        }
    }

    private async Task RecordAsync(DispatchApprovalRequestEmailMessage command, bool succeeded, CancellationToken cancellationToken)
    {
        try
        {
            await persistence.RecordEmailResultAsync(
                command.WorkshopId,
                command.RequestId,
                command.ExpectedTokenHash,
                succeeded,
                timeProvider.GetUtcNow(),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRecordFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {TemplateKind} attempt {Attempt} failed with {FailureType}.")]
    private static partial void LogAttemptFailed(ILogger logger, string templateKind, int attempt, string failureType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recording approval email status failed with {FailureType}.")]
    private static partial void LogRecordFailed(ILogger logger, string failureType);
}
