using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Persistence.Repositories;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>
/// The queue of saved customer messages. Claim: one due row is taken with SKIP LOCKED and leased, then the transaction
/// ends. Record: the result is written in a new transaction. No lock is held while Messages is called.
/// </summary>
internal sealed class JobMessageDispatchStore(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    JobMessageTriggers triggers)
{
    public const int WorkshopBatchSize = 100;
    private const string ConsentWithdrawn = "ConsentWithdrawn";

    /// <summary>Not a reason to drop the message, only to wait: what became of an earlier one is not known yet.</summary>
    public const string EarlierUnsettled = "EarlierUnsettled";

    /// <summary>
    /// The workshops with a message to send or a status to read. Runs with no workshop set; the
    /// job_messages_dispatch_scan policy shows only due rows, and only while app.message_dispatch_cutoff is set.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> FindWorkshopsWithWorkAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.MessageDispatchCutoffSetting, now.ToString("O")),
            ],
            cancellationToken);
        var workshops = await dbContext.JobMessages
            .AsNoTracking()
            .Where(m => m.NextActionAt <= now)
            .GroupBy(m => m.WorkshopId)
            .OrderBy(g => g.Min(m => m.NextActionAt))
            .Select(g => g.Key)
            .Take(WorkshopBatchSize)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return workshops;
    }

    /// <summary>
    /// One row at a time, right before it is sent: a claim is counted as an attempt, so a message that was only
    /// waiting behind another must not be claimed.
    /// </summary>
    public async Task<JobMessage?> ClaimNextAsync(
        Guid workshopId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var due = await dbContext.JobMessages
            .Where(m => m.WorkshopId == workshopId && m.NextActionAt <= now)
            .OrderBy(m => m.NextActionAt)
            .Take(1)
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        var message = due.SingleOrDefault();
        message?.Claim(now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return message;
    }

    /// <summary>
    /// Why the message must not leave any more, or null. Staff may have turned the customer's answer off, changed the
    /// number, or changed the job after the message was saved.
    /// </summary>
    public async Task<string?> FindObstacleAsync(JobMessage message, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (message.ConsentAnswerId is not { } answerId)
        {
            return ConsentWithdrawn;
        }

        await using var tx = await dbContext.BeginWorkshopTransactionAsync(message.WorkshopId, cancellationToken);
        var allowed = await dbContext.Jobs.AsNoTracking()
            .Where(j => j.WorkshopId == message.WorkshopId && j.Id == message.JobId)
            .Join(
                dbContext.Customers.Where(c => c.WorkshopId == message.WorkshopId),
                j => j.CustomerId,
                c => c.Id,
                (_, c) => c)
            .AnyAsync(c => c.MessagesAllowed == true && c.MessagesAnswerId == answerId, cancellationToken);
        var job = await dbContext.Jobs.AsNoTracking()
            .SingleAsync(j => j.WorkshopId == message.WorkshopId && j.Id == message.JobId, cancellationToken);
        var timeZone = await dbContext.Workshops.AsNoTracking()
            .Where(w => w.Id == message.WorkshopId)
            .Select(w => w.TimeZone)
            .SingleAsync(cancellationToken);

        var known = message.Kind == JobMessageKind.JobDelayed
            ? await CustomerHandoverDay.FindAsync(dbContext, job, message.RecipientPhone, message, cancellationToken)
            : null;
        await tx.CommitAsync(cancellationToken);
        if (!allowed)
        {
            return ConsentWithdrawn;
        }

        if (JobMessageTriggers.IsObsolete(message, job, known, timeZone, now))
        {
            return JobMessage.Replaced;
        }

        // News only when an earlier message with a day at least as late did not reach the customer.
        return known?.Unsettled.Any(day => day >= message.HandoverDate) == true ? EarlierUnsettled : null;
    }

    /// <summary>
    /// Applies one result. Nothing is written when another replica took the message over in between. A delay that
    /// failed may make a later change news, so both are saved together, with the job locked before its message. While
    /// staff are saving that job, the result waits for the next pass.
    /// </summary>
    public async Task RecordAsync(
        JobMessage claimed, Action<JobMessage> apply, DateTimeOffset now, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        var (status, attempts) = (claimed.Status, claimed.Attempts);
        apply(claimed);
        var isLostDelay = claimed is { Kind: JobMessageKind.JobDelayed, Status: JobMessageStatus.Failed };
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(claimed.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var job = isLostDelay ? await TryLockJobAsync(claimed, cancellationToken) : null;
        var message = await dbContext.JobMessages
            .Where(m => m.WorkshopId == claimed.WorkshopId && m.Id == claimed.Id)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (message is not null && message.Status == status && message.Attempts == attempts)
        {
            (isLostDelay && job is null ? m => m.HoldBack(now) : apply)(message);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (job is not null)
            {
                await triggers.ReconsiderDelayAsync(job, message, now, cancellationToken);
            }
        }

        await tx.CommitAsync(cancellationToken);
    }

    /// <summary>Null while someone else changes the job.</summary>
    private async Task<Job?> TryLockJobAsync(JobMessage message, CancellationToken cancellationToken)
    {
        var jobs = await dbContext.Jobs
            .Where(j => j.WorkshopId == message.WorkshopId && j.Id == message.JobId)
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        return jobs.SingleOrDefault();
    }
}
