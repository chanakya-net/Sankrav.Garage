using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Hosting;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>
/// Sends the messages staff asked for and then follows their delivery status. Each workshop has its own scope and
/// failure boundary. Sending twice is harmless: a retry repeats the same dispatch ID and content.
/// </summary>
public sealed partial class JobMessageDispatcher(
    IServiceScopeFactory scopes,
    ICustomerMessaging messaging,
    TimeProvider time,
    ILogger<JobMessageDispatcher> logger)
{
    /// <summary>
    /// Messages refuses an answer dated later than its own clock. One saved moments ago is tried again, not given up.
    /// </summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(10);

    /// <summary>Per workshop and pass, so one busy workshop does not hold up the others.</summary>
    private const int MessagesPerPass = 10;

    /// <summary>One pass. Returns how many messages were handed over or had their status read.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> workshops;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<JobMessageDispatchStore>();
            workshops = await store.FindWorkshopsWithWorkAsync(time.GetUtcNow(), cancellationToken);
        }

        var handled = 0;
        foreach (var workshopId in workshops)
        {
            cancellationToken.ThrowIfCancellationRequested();
            handled += await RunWorkshopAsync(workshopId, cancellationToken);
        }

        return handled;
    }

    private async Task<int> RunWorkshopAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        var handled = 0;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<JobMessageDispatchStore>();
            for (; handled < MessagesPerPass; handled++)
            {
                var message = await store.ClaimNextAsync(workshopId, time.GetUtcNow(), cancellationToken);
                if (message is null)
                {
                    break;
                }

                var apply = message.Status == JobMessageStatus.Waiting
                    ? await SendAsync(store, message, cancellationToken)
                    : await ReadStatusAsync(message, cancellationToken);

                // Written even when shutting down: the message may already have left.
                await store.RecordAsync(message, apply, CancellationToken.None);
            }

            return handled;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The claimed row without a result is due again after JobMessage.ClaimLease.
            LogWorkshopFailed(logger, ex.GetType().Name);
            return handled;
        }
    }

    private async Task<Action<JobMessage>> SendAsync(
        JobMessageDispatchStore store,
        JobMessage message,
        CancellationToken cancellationToken)
    {
        if (time.GetUtcNow() >= message.ExpiresAt)
        {
            return m => GiveUp(m, "NotSentInTime");
        }

        if (!await store.IsStillAllowedAsync(message, cancellationToken))
        {
            return m => GiveUp(m, "ConsentWithdrawn");
        }

        var registered = await messaging.RegisterConsentAsync(ToConsent(message), cancellationToken);
        if (registered == ConsentOutcome.Rejected && time.GetUtcNow() - message.ConsentAnsweredAt > ClockTolerance)
        {
            return m => GiveUp(m, "ConsentRejected");
        }

        if (registered != ConsentOutcome.Registered)
        {
            return m => m.HoldBack(time.GetUtcNow());
        }

        var outcome = await messaging.SendAsync(ToCustomerMessage(message), cancellationToken);
        return outcome switch
        {
            CustomerMessageOutcome.Queued => m => m.MarkQueued(time.GetUtcNow()),
            CustomerMessageOutcome.Rejected => m => GiveUp(m, "Rejected"),
            _ => m => m.RetryLater(time.GetUtcNow()),
        };
    }

    /// <summary>A lost confirmation is not proof that nothing was sent, so only a first attempt can fail here.</summary>
    private void GiveUp(JobMessage message, string outcome)
    {
        if (message.MayHaveLeft)
        {
            message.LeaveUnconfirmed(time.GetUtcNow());
        }
        else
        {
            message.Fail(outcome, time.GetUtcNow());
        }
    }

    private async Task<Action<JobMessage>> ReadStatusAsync(JobMessage message, CancellationToken cancellationToken)
    {
        try
        {
            var delivery = await messaging.GetStatusAsync(message.DispatchId, cancellationToken);
            return delivery is null
                ? m => m.RetryLater(time.GetUtcNow())
                : m => m.ApplyDelivery(ToStatus(delivery), delivery.Reason, delivery.Version, time.GetUtcNow());
        }
        catch (Exception ex) when (
            ex is HttpRequestException or JsonException or OperationCanceledException
            && !cancellationToken.IsCancellationRequested)
        {
            LogStatusFailed(logger, ex.GetType().Name);
            return m => m.RetryLater(time.GetUtcNow());
        }
    }

    /// <summary>
    /// Null for a state that says nothing new: Messages still has it. Conflicting reports never count as a failure,
    /// because staff could then send the message twice. A delivery receipt still proves that it arrived.
    /// </summary>
    internal static JobMessageStatus? ToStatus(MessageDeliveryStatus delivery) =>
        delivery.State switch
        {
            "Delivered" => JobMessageStatus.Delivered,
            "Read" => JobMessageStatus.Read,
            "Unknown" => JobMessageStatus.Unconfirmed,
            _ when delivery.Conflict => JobMessageStatus.Unconfirmed,
            "Accepted" or "Simulated" or "Sent" => JobMessageStatus.Sent,
            "Failed" or "Suppressed" or "Expired" => JobMessageStatus.Failed,
            _ => null,
        };

    internal static CustomerConsent ToConsent(JobMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new CustomerConsent(
            ConsentReference(message), message.TemplateKey, message.RecipientPhone, message.ConsentAnsweredAt!.Value)
        {
            Notice = message.ConsentNotice,
        };
    }

    private static string ConsentReference(JobMessage message) => message.ConsentAnswerId!.Value.ToString("N");

    internal static CustomerMessage ToCustomerMessage(JobMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new CustomerMessage
        {
            MessageId = message.DispatchId,
            PhoneNumber = message.RecipientPhone,
            ConsentReference = ConsentReference(message),
            TransactionReference = message.JobId.ToString("N"),
            TemplateKey = message.TemplateKey,
            Locale = message.Locale,
            Revision = message.Revision,
            Category = message.Category,
            RequestedAt = message.RequestedAt,
            ExpiresAt = message.ExpiresAt,
            Body = [.. message.Body.Select(f => new MessageField(f.Name, f.Value))],
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Customer messages of one workshop failed ({ExceptionType}); retries later.")]
    private static partial void LogWorkshopFailed(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Customer message status was not read ({ExceptionType}); retries later.")]
    private static partial void LogStatusFailed(ILogger logger, string exceptionType);
}

/// <summary>Runs the dispatcher every few seconds. Registered only when messaging is on.</summary>
public sealed partial class JobMessageWorker(JobMessageDispatcher dispatcher, ILogger<JobMessageWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicWork.RunAsync(
            PollInterval,
            runAtStart: true,
            dispatcher.RunOnceAsync,
            ex => LogFailed(logger, ex.GetType().Name),
            stoppingToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Customer message run failed ({ExceptionType}); retries next run.")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
