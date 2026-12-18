using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Persistence.Repositories;

namespace Sankrav.Garage.Infrastructure.Notifications.Push;

/// <summary>One claimed push: everything the sender needs, read inside the claiming transaction.</summary>
/// <remarks>Attempt is the row's attempt count after this claim: the claim's identity when its result is recorded.</remarks>
internal sealed record PushAttempt(Guid WorkshopId, Guid AlertId, Guid BindingId, string Token, string TokenHash, int Attempt)
{
    public override string ToString() => nameof(PushAttempt);
}

/// <summary>The sender's answer for one attempt; null when the sender was never called.</summary>
internal sealed record PushAttemptResult(PushAttempt Attempt, PushSendOutcome? Outcome);

/// <summary>One claim: how many due rows it locked and re-checked (Scanned), and which of them may be sent.</summary>
internal sealed record PushClaim(int Scanned, IReadOnlyList<PushAttempt> Attempts);

/// <summary>
/// The push ledger. Plan: a committed alert with push_pending gets one push_deliveries row per binding of its member
/// (the key (workshop, alert, binding) makes it once only). Claim: a due row is re-checked and moved to Sending
/// before the push service is called. Record: the result is written in a new transaction. Every step starts with an
/// empty change tracker, so nothing tracked by one step is reloaded row by row under the next step's locks.
/// </summary>
internal sealed class PushDispatchStore(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
{
    public const int BatchSize = 100;
    public const int MaxAttempts = 5;

    /// <summary>Rows claimed (moved to Sending) at once; their results are recorded before the next claim.</summary>
    public const int ClaimBatchSize = 10;

    /// <summary>The most pushes one workshop may attempt in one pass, so one busy workshop cannot hold up the rest.</summary>
    public const int MaxSendsPerWorkshopRun = 50;

    /// <summary>
    /// A row still Sending this long after its claim was abandoned (the process died between claim and record): far
    /// longer than one claim batch can take (each send times out after 10 s).
    /// </summary>
    public static readonly TimeSpan SendingLease = TimeSpan.FromMinutes(15);

    /// <summary>An alert not planned within a day (the dispatcher was off) is not pushed any more: it is old news.</summary>
    public static readonly TimeSpan MaxAlertAge = TimeSpan.FromHours(24);

    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The workshops with alerts to plan, pushes due or claims abandoned. Runs with no workshop set; the
    /// staff_alerts_push_scan and push_deliveries_dispatch_scan policies show only such rows, and only while
    /// app.push_dispatch_cutoff is set.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> FindWorkshopsWithWorkAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.PushDispatchCutoffSetting, now.ToString("O")),
            ],
            cancellationToken);
        var toPlan = await dbContext.StaffAlerts
            .AsNoTracking()
            .Where(a => a.PushPending && a.CreatedAt <= now)
            .Select(a => a.WorkshopId)
            .Distinct()
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        var due = await dbContext.PushDeliveries
            .AsNoTracking()
            .Where(d => d.Status == PushDeliveryStatus.Pending && d.NextAttemptAt <= now)
            .Select(d => d.WorkshopId)
            .Distinct()
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        var staleBefore = now - SendingLease;
        var abandoned = await dbContext.PushDeliveries
            .AsNoTracking()
            .Where(d => d.Status == PushDeliveryStatus.Sending && d.UpdatedAt <= staleBefore)
            .Select(d => d.WorkshopId)
            .Distinct()
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return toPlan.Union(due).Union(abandoned).ToList();
    }

    public async Task<int> PlanAsync(Guid workshopId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Each step starts untracked: rows tracked by an earlier step (the deliveries just planned) would otherwise be
        // reloaded one by one under the next step's row locks.
        dbContext.ChangeTracker.Clear();
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var alerts = await dbContext.StaffAlerts
            .Where(a => a.WorkshopId == workshopId && a.PushPending)
            .OrderBy(a => a.CreatedAt)
            .Take(BatchSize)
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        if (alerts.Count == 0)
        {
            await tx.CommitAsync(cancellationToken);
            return 0;
        }

        var memberIds = alerts.Select(a => a.MemberId).Distinct().ToArray();
        var alertIds = alerts.Select(a => a.Id).ToArray();
        var bindings = await dbContext.DevicePushBindings
            .AsNoTracking()
            .Where(b => b.WorkshopId == workshopId && memberIds.Contains(b.MemberId))
            .Select(b => new { b.BindingId, b.MemberId })
            .ToListAsync(cancellationToken);
        var known = (await dbContext.PushDeliveries
                .AsNoTracking()
                .Where(d => d.WorkshopId == workshopId && alertIds.Contains(d.AlertId))
                .Select(d => new { d.AlertId, d.BindingId })
                .ToListAsync(cancellationToken))
            .Select(d => (d.AlertId, d.BindingId))
            .ToHashSet();

        var planned = 0;
        foreach (var alert in alerts)
        {
            alert.MarkPushPlanned();
            if (alert.CreatedAt < now - MaxAlertAge)
            {
                continue;
            }

            foreach (var binding in bindings.Where(b => b.MemberId == alert.MemberId && !known.Contains((alert.Id, b.BindingId))))
            {
                dbContext.PushDeliveries.Add(PushDelivery.Create(workshopId, alert.Id, binding.BindingId, alert.MemberId, now));
                planned++;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return planned;
    }

    /// <summary>
    /// Ends claims abandoned by a crash between claim and record (still Sending after SendingLease) as Failed
    /// (Abandoned). They are never sent again, since the push may have left; this only stops them lingering.
    /// A late RecordAsync for such a row changes nothing: it only updates rows still Sending.
    /// </summary>
    public async Task<int> AbandonStaleClaimsAsync(Guid workshopId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var staleBefore = now - SendingLease;
        var stale = await dbContext.PushDeliveries
            .Where(d => d.WorkshopId == workshopId && d.Status == PushDeliveryStatus.Sending && d.UpdatedAt <= staleBefore)
            .OrderBy(d => d.UpdatedAt)
            .Take(BatchSize)
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        foreach (var delivery in stale)
        {
            delivery.Fail("Abandoned", now);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return stale.Count;
    }

    /// <summary>
    /// Locks due rows (SKIP LOCKED, so two dispatchers never take the same row), re-checks each against the live
    /// data and moves the allowed ones to Sending, committed before anything is sent: a row is attempted once per
    /// claim, and a claim whose result is never recorded (a crash mid-send) is never sent again.
    /// </summary>
    public async Task<PushClaim> ClaimAsync(Guid workshopId, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var due = await dbContext.PushDeliveries
            .Where(d => d.WorkshopId == workshopId && d.Status == PushDeliveryStatus.Pending && d.NextAttemptAt <= now)
            .OrderBy(d => d.NextAttemptAt)
            .Take(Math.Clamp(limit, 1, ClaimBatchSize))
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        if (due.Count == 0)
        {
            await tx.CommitAsync(cancellationToken);
            return new PushClaim(0, []);
        }

        var facts = await PushEligibility.LoadAsync(dbContext, workshopId, due, now, cancellationToken);
        var attempts = new List<PushAttempt>();
        foreach (var delivery in due)
        {
            var refusal = facts.Refusal(delivery);
            if (refusal is not null)
            {
                delivery.Suppress(refusal, now);
                continue;
            }

            var binding = facts.Binding(delivery.BindingId)!;
            delivery.StartAttempt(now);
            attempts.Add(new PushAttempt(
                workshopId,
                delivery.AlertId,
                delivery.BindingId,
                binding.Token,
                binding.TokenHash,
                delivery.Attempts));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new PushClaim(due.Count, attempts);
    }

    public async Task RecordAsync(
        Guid workshopId,
        IReadOnlyList<PushAttemptResult> results,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (results.Count == 0)
        {
            return;
        }

        // Locked (FOR UPDATE, bounded by the lock timeout: this runs uncancellable at shutdown), so a concurrent
        // AbandonStaleClaimsAsync either waits and then no longer sees the row as Sending, or has already ended it
        // and this skips it. Only the same claim (still Sending, same attempt count) takes the result.
        dbContext.ChangeTracker.Clear();
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var alertIds = results.Select(r => r.Attempt.AlertId).Distinct().ToArray();
        var rows = await dbContext.PushDeliveries
            .Where(d => d.WorkshopId == workshopId && alertIds.Contains(d.AlertId) && d.Status == PushDeliveryStatus.Sending)
            .OrderBy(d => d.AlertId)
            .ThenBy(d => d.BindingId)
            .ForUpdate()
            .LockListAsync(dbContext, cancellationToken);
        var refusedTokens = new List<PushAttempt>();
        foreach (var result in results)
        {
            var row = rows.SingleOrDefault(d => d.AlertId == result.Attempt.AlertId
                && d.BindingId == result.Attempt.BindingId
                && d.Attempts == result.Attempt.Attempt);
            if (row is not null && Apply(row, result, now))
            {
                refusedTokens.Add(result.Attempt);
            }
        }

        await DeleteRefusedBindingsAsync(workshopId, refusedTokens, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Removes only the bindings that still hold a refused token (a re-registration keeps working). The rows are
    /// locked in one statement ordered by binding_id, so two dispatchers recording overlapping batches always lock
    /// them in the same order and cannot deadlock.
    /// </summary>
    private async Task DeleteRefusedBindingsAsync(
        Guid workshopId,
        List<PushAttempt> refused,
        CancellationToken cancellationToken)
    {
        if (refused.Count == 0)
        {
            return;
        }

        var bindingIds = refused.Select(a => a.BindingId).Distinct().ToArray();
        var bindings = await dbContext.DevicePushBindings
            .Where(b => b.WorkshopId == workshopId && bindingIds.Contains(b.BindingId))
            .OrderBy(b => b.BindingId)
            .ForUpdate()
            .LockListAsync(dbContext, cancellationToken);
        var stillRefused = bindings.Where(b => refused.Any(a =>
            a.BindingId == b.BindingId && string.Equals(a.TokenHash, b.TokenHash, StringComparison.OrdinalIgnoreCase)));
        dbContext.DevicePushBindings.RemoveRange(stillRefused);
    }

    /// <summary>Applies one result to its row; true when the token was refused and its binding must go.</summary>
    private static bool Apply(PushDelivery row, PushAttemptResult result, DateTimeOffset now)
    {
        switch (result.Outcome)
        {
            case null:
                row.ReleaseUnattempted(now);
                return false;
            case PushSendOutcome.Sent:
                row.MarkSent(now);
                return false;
            case PushSendOutcome.Transient:
                row.RetryLater(MaxAttempts, RetryDelay(row.Attempts), now);
                return false;
            case PushSendOutcome.TokenInvalid:
                row.Fail("TokenInvalid", now);
                return true;
            default:
                row.Fail("Rejected", now);
                return false;
        }
    }

    /// <summary>30 s, 1 min, 2 min, 4 min … capped at 10 min.</summary>
    internal static TimeSpan RetryDelay(int attempts)
    {
        var factor = Math.Pow(2, Math.Clamp(attempts - 1, 0, 10));
        var delay = TimeSpan.FromTicks((long)(FirstRetryDelay.Ticks * factor));
        return delay < MaxRetryDelay ? delay : MaxRetryDelay;
    }
}
