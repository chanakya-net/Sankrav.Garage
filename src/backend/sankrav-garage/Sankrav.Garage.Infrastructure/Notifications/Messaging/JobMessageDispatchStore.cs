using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Persistence.Repositories;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>
/// The queue of saved customer messages. Claim: one due row is taken with SKIP LOCKED and leased, then the transaction
/// ends. Record: the result is written in a new transaction. No lock is held while Messages is called.
/// </summary>
internal sealed class JobMessageDispatchStore(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
{
    public const int WorkshopBatchSize = 100;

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
    /// Whether the answer the message relies on is still the customer's answer. Staff may have turned it off, or
    /// changed the number, after the button was pressed.
    /// </summary>
    public async Task<bool> IsStillAllowedAsync(JobMessage message, CancellationToken cancellationToken)
    {
        if (message.ConsentAnswerId is not { } answerId)
        {
            return false;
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
        await tx.CommitAsync(cancellationToken);
        return allowed;
    }

    /// <summary>Applies one result. Nothing is written when another replica took the message over in between.</summary>
    public async Task RecordAsync(JobMessage claimed, Action<JobMessage> apply, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(claimed.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var message = await dbContext.JobMessages
            .Where(m => m.WorkshopId == claimed.WorkshopId && m.Id == claimed.Id)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (message is not null && message.Status == claimed.Status && message.Attempts == claimed.Attempts)
        {
            apply(message);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }
}
