using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Messages;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>What a message would hold now, or why it cannot be sent.</summary>
internal sealed record JobMessageDraft(JobMessageBlock? Blocked, string? Phone, JobMessageContent? Content)
{
    public JobMessageConsent? Consent { get; init; }

    /// <summary>For a delay: the later day it tells.</summary>
    public DateOnly? HandoverDate { get; init; }

    /// <summary>For a delay: when that day was chosen.</summary>
    public DateTimeOffset? HandoverChosenAt { get; init; }
}

/// <summary>Who changed the job and when.</summary>
public sealed record JobMessageCause(Guid MemberId, DateTimeOffset Now);

/// <summary>
/// Saves the customer's message in the transaction of the change it tells about, so both are kept or neither. The
/// caller has saved its own change and holds the job lock. A problem here never undoes that change: it is rolled back
/// to a savepoint and logged, and the job screen then offers to send the message.
/// </summary>
public sealed partial class JobMessageTriggers(
    GarageDbContext dbContext,
    ICustomerMessaging messaging,
    ApprovalMessageLookup templates,
    IOptions<MessagingOptions> options,
    ILogger<JobMessageTriggers> logger)
{
    private const string Savepoint = "customer_message";

    public Task JobOpenedAsync(Job job, JobMessageCause cause, CancellationToken cancellationToken) =>
        GuardAsync(() => QueueAsync(job, JobMessageKind.JobReceived, cause, cancellationToken), cancellationToken);

    public async Task JobCompletedAsync(Job job, JobMessageCause cause, CancellationToken cancellationToken)
    {
        await StopUnsentAsync(job, JobMessageKind.JobDelayed, cause, cancellationToken);
        await GuardAsync(() => QueueAsync(job, JobMessageKind.VehicleReady, cause, cancellationToken), cancellationToken);
    }

    /// <param name="job">The job after the change.</param>
    /// <param name="handoverBefore">The expected handover before the change.</param>
    /// <param name="wasLocked">True when the job was complete or closed before the change.</param>
    /// <param name="cause">Who changed the job and when.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    public async Task JobChangedAsync(
        Job job,
        DateOnly? handoverBefore,
        bool wasLocked,
        JobMessageCause cause,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(cause);
        if (wasLocked && !job.IsWorkLocked)
        {
            // Reopened for corrections: the vehicle is not ready after all.
            await StopUnsentAsync(job, JobMessageKind.VehicleReady, cause, cancellationToken);
        }

        if (job.IsWorkLocked && (!wasLocked || job.WorkStatus == JobWorkStatus.Cancelled))
        {
            await JobLockedAsync(job, cause, cancellationToken);
        }
        else if (job.ExpectedHandover != handoverBefore)
        {
            await HandoverMovedAsync(job, cause, cancellationToken);
        }
    }

    /// <summary>
    /// A message about a delay did not reach the customer after all. When the job's day was changed in the meantime,
    /// that change may be news again. A choice that staff stopped, or that could not be sent, is left to staff.
    /// Runs in the transaction that records the failure, with the job locked.
    /// </summary>
    internal Task ReconsiderDelayAsync(Job job, JobMessage failed, DateTimeOffset now, CancellationToken cancellationToken) =>
        GuardAsync(
            async () =>
            {
                var known = await CustomerHandoverDay.FindAsync(dbContext, job, failed.RecipientPhone, null, cancellationToken);
                var chosenAt = known?.LastMove;
                var isLeftToStaff = await dbContext.JobMessages.AsNoTracking().AnyAsync(
                    m => m.WorkshopId == job.WorkshopId && m.JobId == job.Id && m.HandoverDate == job.ExpectedHandover
                        && m.Status == JobMessageStatus.Failed && m.Outcome != JobMessage.Replaced
                        && m.RequestedAt >= chosenAt,
                    cancellationToken);
                if (known is not null && !isLeftToStaff)
                {
                    var cause = new JobMessageCause(known.MovedBy ?? failed.RequestedBy, now);
                    await QueueAsync(job, JobMessageKind.JobDelayed, cause, cancellationToken);
                }
            },
            cancellationToken);

    /// <summary>
    /// The job moved on after the message was saved, so it would now tell the customer something untrue. The
    /// dispatcher asks this right before it sends.
    /// </summary>
    internal static bool IsObsolete(
        JobMessage message, Job job, CustomerHandoverDay? known, string timeZone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Kind == JobMessageKind.JobReceived)
        {
            return false;
        }

        // A day chosen again is a new choice, which staff can stop for as long as any other.
        var isOtherChoice = message.Kind == JobMessageKind.JobDelayed
            && (job.ExpectedHandover != message.HandoverDate
                || message.RequestedAt <= known?.Since
                || (message.RequestedAt < known?.LastMove && !message.MayHaveLeft));
        return isOtherChoice || NotNow(job, message.Kind, known, Today(timeZone, now)) is not null;
    }

    internal async Task<JobMessageDraft> DraftAsync(
        Job job,
        JobMessageKind kind,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // The customer's number as it is now, so a corrected number works for a job already open.
        var customer = await dbContext.Customers.AsNoTracking()
            .Where(c => c.WorkshopId == job.WorkshopId && c.Id == job.CustomerId)
            .Select(c => new { c.Phone, c.MessagesAllowed, c.MessagesAnswerId, c.MessagesAnsweredAt, c.MessagesNotice })
            .SingleAsync(cancellationToken);
        var phone = ContactNormalization.IndianMobile(customer.Phone);
        if (!messaging.IsEnabled)
        {
            return new JobMessageDraft(JobMessageBlock.Off, phone, null);
        }

        var workshop = await dbContext.Workshops.AsNoTracking()
            .Where(w => w.Id == job.WorkshopId)
            .Select(w => new { w.Name, w.Phone, w.TimeZone })
            .SingleAsync(cancellationToken);
        var isDelay = kind == JobMessageKind.JobDelayed;
        var known = isDelay ? await CustomerHandoverDay.FindAsync(dbContext, job, phone, null, cancellationToken) : null;
        var day = isDelay ? job.ExpectedHandover : null;
        if (NotNow(job, kind, known, Today(workshop.TimeZone, now)) is { } notNow)
        {
            return new JobMessageDraft(notNow, phone, null);
        }

        if (phone is null)
        {
            return new JobMessageDraft(JobMessageBlock.PhoneNotIndian, null, null);
        }

        if (await IsAlreadySentAsync(job, kind, phone, day, cancellationToken))
        {
            return new JobMessageDraft(JobMessageBlock.AlreadySent, phone, null);
        }

        if (customer is not { MessagesAllowed: true, MessagesAnswerId: { } answerId, MessagesAnsweredAt: { } answeredAt })
        {
            var block = customer.MessagesAllowed == false ? JobMessageBlock.ConsentDeclined : JobMessageBlock.ConsentMissing;
            return new JobMessageDraft(block, phone, null);
        }

        var facts = new JobMessageFacts(workshop.Name, workshop.Phone, job.RegistrationAtIntake, job.JobNumber)
        {
            ReadyDate = day,
        };
        var content = JobMessageComposer.Compose(kind, await templates.ListTemplatesAsync(cancellationToken), facts);
        return new JobMessageDraft(content is null ? JobMessageBlock.TemplateUnavailable : null, phone, content)
        {
            Consent = new JobMessageConsent(answerId, answeredAt, customer.MessagesNotice),
            HandoverDate = day,
            HandoverChosenAt = known?.LastMove,
        };
    }

    /// <summary>Adds the message and its history entry. The caller saves them.</summary>
    internal void Add(Job job, JobMessageInput message, DateTimeOffset now)
    {
        dbContext.JobMessages.Add(JobMessage.Create(message, now));
        dbContext.JobEvents.Add(JobEvent.Record(
            job,
            JobEventKind.CustomerMessageRequested,
            [new JobFieldChange("message", null, message.Kind.ToString())],
            message.RequestedBy,
            now));
    }

    private static JobMessageBlock? NotNow(Job job, JobMessageKind kind, CustomerHandoverDay? known, DateOnly today) =>
        kind switch
        {
            JobMessageKind.JobReceived => job.IsWorkLocked ? JobMessageBlock.JobClosed : null,
            JobMessageKind.JobDelayed => !job.IsWorkLocked && job.ExpectedHandover is { } day && day > known?.Day && day >= today
                ? null
                : JobMessageBlock.NotNeeded,
            JobMessageKind.VehicleReady => job is { IsWorkComplete: true, CompletedAt: not null } ? null : JobMessageBlock.NotNeeded,
            JobMessageKind.JobCancelled => job.WorkStatus == JobWorkStatus.Cancelled ? null : JobMessageBlock.NotNeeded,
            _ => JobMessageBlock.NotNeeded,
        };

    private static DateOnly Today(string timeZone, DateTimeOffset now) =>
        DateOnly.FromDateTime(
            TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
                ? TimeZoneInfo.ConvertTime(now, zone).DateTime
                : now.UtcDateTime);

    private Task<bool> IsAlreadySentAsync(
        Job job,
        JobMessageKind kind,
        string phone,
        DateOnly? day,
        CancellationToken cancellationToken) =>
        dbContext.JobMessages.AsNoTracking().AnyAsync(
            m => m.WorkshopId == job.WorkshopId && m.JobId == job.Id && m.Kind == kind && m.RecipientPhone == phone
                && m.HandoverDate == day
                && m.Status != JobMessageStatus.Failed,
            cancellationToken);

    private async Task JobLockedAsync(Job job, JobMessageCause cause, CancellationToken cancellationToken)
    {
        await StopUnsentAsync(job, JobMessageKind.JobDelayed, cause, cancellationToken);
        if (job.WorkStatus == JobWorkStatus.Cancelled)
        {
            await StopUnsentAsync(job, JobMessageKind.VehicleReady, cause, cancellationToken);
            await GuardAsync(
                () => QueueAsync(job, JobMessageKind.JobCancelled, cause, cancellationToken), cancellationToken);
        }
    }

    /// <summary>Only the final day is told, and nothing when it is no later than the day the customer has in mind.</summary>
    private async Task HandoverMovedAsync(Job job, JobMessageCause cause, CancellationToken cancellationToken)
    {
        await StopUnsentAsync(job, JobMessageKind.JobDelayed, cause, cancellationToken);
        await GuardAsync(() => QueueAsync(job, JobMessageKind.JobDelayed, cause, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Stops the messages of a kind that have not left. One that is being sent right now cannot be stopped here; the
    /// dispatcher checks it once more. Kept even when the message that replaces them cannot be saved.
    /// </summary>
    private Task StopUnsentAsync(Job job, JobMessageKind kind, JobMessageCause cause, CancellationToken cancellationToken) =>
        GuardAsync(
            async () =>
            {
                var waiting = await dbContext.JobMessages
                    .Where(m => m.WorkshopId == job.WorkshopId && m.JobId == job.Id && m.Kind == kind
                        && m.Status == JobMessageStatus.Waiting)
                    .ForNoKeyUpdate()
                    .LockListAsync(dbContext, cancellationToken);
                foreach (var message in waiting)
                {
                    message.Stop(JobMessage.Replaced, cause.Now);
                }

                await dbContext.SaveChangesAsync(cancellationToken);
            },
            cancellationToken);

    private async Task QueueAsync(
        Job job,
        JobMessageKind kind,
        JobMessageCause cause,
        CancellationToken cancellationToken)
    {
        var draft = await DraftAsync(job, kind, cause.Now, cancellationToken);
        if (draft is { Blocked: null, Phone: { } phone, Content: { } content, Consent: { } consent })
        {
            var waits = kind is JobMessageKind.JobDelayed or JobMessageKind.JobCancelled;
            Add(
                job,
                new JobMessageInput(Guid.NewGuid(), job.WorkshopId, job.Id, kind, phone, content, cause.MemberId)
                {
                    Consent = consent,
                    HandoverDate = draft.HandoverDate,
                    Wait = waits ? options.Value.ChangeNoticeDelay : TimeSpan.Zero,
                },
                cause.Now);
        }
        else
        {
            LogNotQueued(logger, kind, draft.Blocked);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task GuardAsync(Func<Task> work, CancellationToken cancellationToken)
    {
        if (!messaging.IsEnabled)
        {
            return;
        }

        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A customer message is saved in the transaction of its job.");
        await transaction.CreateSavepointAsync(Savepoint, cancellationToken);
        try
        {
            await work();
            await transaction.ReleaseSavepointAsync(Savepoint, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, ex.GetType().Name);
            await transaction.RollbackToSavepointAsync(Savepoint, cancellationToken);
            foreach (var entry in dbContext.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Customer message {Kind} was not sent: {Reason}.")]
    private static partial void LogNotQueued(ILogger logger, JobMessageKind kind, JobMessageBlock? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A customer message was not saved ({ExceptionType}). The job change is kept.")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}
