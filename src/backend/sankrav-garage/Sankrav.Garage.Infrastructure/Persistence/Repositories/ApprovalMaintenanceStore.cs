using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Ends requests past their end time, removes ended viewing sessions, and serves the staff alert list.</summary>
internal sealed class ApprovalMaintenanceStore(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
{
    private const int BatchSize = 200;
    private const int MaxBatchesPerRun = 10;
    private const int AlertListSize = 50;
    private static readonly TimeSpan StaleQueuedEmailTimeout = TimeSpan.FromMinutes(20);

    public async Task<int> ExpireDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ended = 0;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            var due = await ScanAsync(now, cancellationToken);
            if (due.Requests.Count == 0 && due.SessionWorkshops.Count == 0)
            {
                break;
            }

            foreach (var group in due.Requests.GroupBy(r => r.WorkshopId))
            {
                ended += await ExpireWorkshopAsync(group.Key, group.Select(r => r.Id).ToArray(), now, cancellationToken);
            }

            foreach (var workshopId in due.SessionWorkshops)
            {
                await DeleteEndedSessionsAsync(workshopId, now, cancellationToken);
            }

            if (due.Requests.Count < BatchSize)
            {
                break;
            }
        }

        return ended;
    }

    /// <summary>
    /// Stage 4's rule for access-code emails, applied to approval emails: a request whose email is still "queued"
    /// 20 minutes after it was queued (the process stopped before the send finished) is marked failed, and its
    /// sender is told in the app so they can resend or call.
    /// </summary>
    public async Task<int> FailStaleQueuedEmailsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // In batches like ExpireDueAsync, so a backlog (say after an outage) is cleared in one run. A batch that
        // changed nothing (its rows were locked by a send in progress) ends the run; the next run tries again.
        var marked = 0;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            var (found, changed) = await FailStaleQueuedEmailBatchAsync(now, cancellationToken);
            marked += changed;
            if (found < BatchSize || changed == 0)
            {
                break;
            }
        }

        return marked;
    }

    private async Task<(int Found, int Changed)> FailStaleQueuedEmailBatchAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var staleBefore = now - StaleQueuedEmailTimeout;
        List<(Guid WorkshopId, Guid Id)> stale;
        await using (var scanTx = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            await dbContext.SetLocalConfigsAsync(
                [
                    (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                    (PostgresSessionSettings.ApprovalEmailStaleCutoffSetting, staleBefore.ToString("O")),
                ],
                cancellationToken);
            var rows = await dbContext.ApprovalRequests
                .AsNoTracking()
                .Where(r => (r.Status == ApprovalRequestStatus.Sent || r.Status == ApprovalRequestStatus.Opened)
                    && r.EmailStatus == DocumentCodeEmailStatus.Queued
                    && r.EmailQueuedAt <= staleBefore)
                .OrderBy(r => r.EmailQueuedAt)
                .Take(BatchSize)
                .Select(r => new { r.WorkshopId, r.Id })
                .ToListAsync(cancellationToken);
            stale = rows.Select(r => (r.WorkshopId, r.Id)).ToList();
            await scanTx.CommitAsync(cancellationToken);
        }

        var marked = 0;
        foreach (var group in stale.GroupBy(r => r.WorkshopId))
        {
            marked += await FailWorkshopStaleEmailsAsync(group.Key, group.Select(r => r.Id).ToArray(), staleBefore, now, cancellationToken);
        }

        return (stale.Count, marked);
    }

    public async Task<StaffAlertsDto> ListAlertsAsync(WorkshopScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);

        // Only alerts on jobs the member can see now (JobQueries.CanSee): a mechanic moved off a job stops seeing its
        // alerts, with its job number and registration, in the list and in the unread count.
        var seesAll = scope.SeesAllJobs;
        var visible =
            from a in dbContext.StaffAlerts.AsNoTracking()
            join j in dbContext.Jobs.AsNoTracking() on new { a.WorkshopId, Id = a.JobId } equals new { j.WorkshopId, j.Id }
            where a.WorkshopId == scope.WorkshopId
                && a.MemberId == scope.MemberId
                && (seesAll || j.AssignedMemberId == scope.MemberId)
            select new { Alert = a, Job = j };
        var unread = await visible.CountAsync(x => x.Alert.ReadAt == null, cancellationToken);
        var alerts = await (
            from x in visible
            join v in dbContext.Vehicles.AsNoTracking() on new { x.Job.WorkshopId, Id = x.Job.VehicleId } equals new { v.WorkshopId, v.Id }
            orderby x.Alert.CreatedAt descending
            select new StaffAlertDto(
                x.Alert.Id,
                x.Alert.JobId,
                x.Job.JobNumber,
                v.RegistrationNumber,
                x.Alert.Kind,
                x.Alert.ApprovedCount,
                x.Alert.DeclinedCount,
                x.Alert.CustomerComment,
                x.Alert.EstimateVersion,
                x.Alert.CreatedAt,
                x.Alert.ReadAt))
            .Take(AlertListSize)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new StaffAlertsDto(unread, alerts);
    }

    public async Task<ErrorOr<Success>> MarkAlertReadAsync(
        WorkshopScope scope,
        Guid? alertId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);

        // The same visibility as ListAlertsAsync: "mark all read" only touches alerts the member can see now, so an
        // alert on a job they were moved off is still unread if the job comes back to them.
        var seesAll = scope.SeesAllJobs;
        var query = dbContext.StaffAlerts
            .Where(a => a.WorkshopId == scope.WorkshopId && a.MemberId == scope.MemberId && a.ReadAt == null)
            .Where(a => seesAll || dbContext.Jobs.Any(j =>
                j.WorkshopId == a.WorkshopId && j.Id == a.JobId && j.AssignedMemberId == scope.MemberId));
        if (alertId is { } id)
        {
            query = query.Where(a => a.Id == id);
        }

        await query.ExecuteUpdateAsync(s => s.SetProperty(a => a.ReadAt, now), cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    private async Task<(List<(Guid WorkshopId, Guid Id)> Requests, List<Guid> SessionWorkshops)> ScanAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.ApprovalExpiryCutoffSetting, now.ToString("O")),
            ],
            cancellationToken);
        var requests = await dbContext.ApprovalRequests
            .AsNoTracking()
            .Where(r => (r.Status == ApprovalRequestStatus.Sent || r.Status == ApprovalRequestStatus.Opened) && r.ExpiresAt <= now)
            .OrderBy(r => r.ExpiresAt)
            .Take(BatchSize)
            .Select(r => new { r.WorkshopId, r.Id })
            .ToListAsync(cancellationToken);
        var sessionWorkshops = await dbContext.ApprovalViewSessions
            .AsNoTracking()
            .Where(s => s.ExpiresAt <= now)
            .Select(s => s.WorkshopId)
            .Distinct()
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return (requests.Select(r => (r.WorkshopId, r.Id)).ToList(), sessionWorkshops);
    }

    private async Task<int> ExpireWorkshopAsync(Guid workshopId, Guid[] ids, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var requests = await dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == workshopId && ids.Contains(r.Id))
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        var ended = 0;
        foreach (var request in requests.Where(r => r.IsWaiting && r.ExpiresAt <= now))
        {
            request.End(ApprovalRequestStatus.Expired, now);
            ended++;
            dbContext.JobEvents.Add(JobEvent.RecordForJob(
                workshopId,
                request.JobId,
                JobEventKind.ApprovalRequestExpired,
                [],
                memberId: null,
                now));
            dbContext.StaffAlerts.Add(StaffAlert.Create(
                workshopId,
                request.JobId,
                request.SentBy,
                StaffAlertKind.ApprovalRequestExpired,
                new StaffAlertDetails(RequestId: request.Id),
                now));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ended;
    }

    private async Task<int> FailWorkshopStaleEmailsAsync(
        Guid workshopId,
        Guid[] ids,
        DateTimeOffset staleBefore,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var requests = await dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == workshopId && ids.Contains(r.Id))
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        var marked = 0;
        foreach (var request in requests.Where(r => r.MarkStaleQueuedEmailFailed(staleBefore)))
        {
            marked++;

            // Dropped because a newer estimate exists, which staff send instead: there is nothing to tell them.
            if (await ApprovalSendStore.IsLatestEstimateAsync(
                    dbContext, workshopId, request.JobId, request.DocumentId, cancellationToken))
            {
                ApprovalSendStore.RecordEmailFailed(dbContext, request, now);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return marked;
    }

    private async Task DeleteEndedSessionsAsync(Guid workshopId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await dbContext.ApprovalViewSessions
            .Where(s => s.WorkshopId == workshopId && s.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }
}
