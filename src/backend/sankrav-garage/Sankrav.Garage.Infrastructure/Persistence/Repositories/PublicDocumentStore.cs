using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

internal sealed class PublicDocumentStore(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
{
    private const int CleanupBatchSize = 200;
    private const int MaxCleanupBatchesPerRun = 10;
    private static readonly TimeSpan StaleQueuedEmailTimeout = TimeSpan.FromMinutes(20);

    public async Task<PublicLinkInspection?> InspectPublicLinkAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await SetTokenLookupScopeAsync(tokenHash, cancellationToken);

        var link = await dbContext.DocumentLinks
            .AsNoTracking()
            .SingleOrDefaultAsync(l => l.TokenHash == tokenHash, cancellationToken);
        if (link is null || !link.IsLive(now))
        {
            await tx.CommitAsync(cancellationToken);
            return null;
        }

        await SwitchToWorkshopScopeAsync(link.WorkshopId, cancellationToken);
        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleAsync(d => d.WorkshopId == link.WorkshopId && d.Id == link.DocumentId, cancellationToken);

        var hasValidSession = await HasActiveSessionAsync(link.WorkshopId, link.Id, sessionHash, now, cancellationToken);
        IReadOnlyList<DocumentPhoto>? photos = null;
        FrozenDocumentContent? content = null;
        if (hasValidSession)
        {
            content = DocumentVersionStore.DeserializeContent(version);
            photos = await LoadPhotosAsync(link.WorkshopId, version.Id, cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return new PublicLinkInspection(
            link.WorkshopId,
            link.Id,
            link.DocumentId,
            link.RecipientEmailMasked,
            version.Language,
            hasValidSession,
            hasValidSession ? version : null,
            content,
            photos);
    }

    public async Task<PublicOpenLinkResult> OpenPublicLinkAsync(
        string tokenHash,
        Func<Guid, string, bool> verifyCode,
        OpaqueToken candidateSession,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        await SetTokenLookupScopeAsync(tokenHash, cancellationToken);

        var lookup = await dbContext.DocumentLinks
            .AsNoTracking()
            .Where(l => l.TokenHash == tokenHash)
            .Select(l => new { l.WorkshopId, l.Id })
            .SingleOrDefaultAsync(cancellationToken);
        if (lookup is null)
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicOpenLinkResult(PublicOpenOutcomeKind.Unavailable, DocumentLanguages.Default);
        }

        await SwitchToWorkshopScopeAsync(lookup.WorkshopId, cancellationToken);
        var link = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == lookup.WorkshopId && l.Id == lookup.Id)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (link is null || !link.IsLive(now))
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicOpenLinkResult(PublicOpenOutcomeKind.Unavailable, DocumentLanguages.Default);
        }

        return await VerifyAndOpenLockedLinkAsync(link, verifyCode, candidateSession, now, tx, cancellationToken);
    }

    public async Task<PublicPdfCheckResult> CheckPublicPdfAccessAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await SetTokenLookupScopeAsync(tokenHash, cancellationToken);

        var link = await dbContext.DocumentLinks
            .AsNoTracking()
            .SingleOrDefaultAsync(l => l.TokenHash == tokenHash, cancellationToken);
        if (link is null || !link.IsLive(now))
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicPdfCheckResult(LinkAvailable: false, SessionValid: false, DocumentLanguages.Default);
        }

        await SwitchToWorkshopScopeAsync(link.WorkshopId, cancellationToken);
        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleAsync(d => d.WorkshopId == link.WorkshopId && d.Id == link.DocumentId, cancellationToken);

        if (!await HasActiveSessionAsync(link.WorkshopId, link.Id, sessionHash, now, cancellationToken))
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicPdfCheckResult(LinkAvailable: true, SessionValid: false, version.Language, link.RecipientEmailMasked);
        }

        var photos = await LoadPhotosAsync(link.WorkshopId, version.Id, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new PublicPdfCheckResult(
            LinkAvailable: true,
            SessionValid: true,
            version.Language,
            link.RecipientEmailMasked,
            new LoadedDocumentForPdf(version, DocumentVersionStore.DeserializeContent(version), photos));
    }

    public async Task<DocumentCleanupCounts> CleanupExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var linksEnded = await CleanupExpiredLinksAsync(now, cancellationToken);
        var sessionsDeleted = await CleanupExpiredSessionsAsync(now, cancellationToken);
        var staleQueuedFailed = await MarkStaleQueuedEmailsFailedAsync(now, cancellationToken);
        return new DocumentCleanupCounts(linksEnded, sessionsDeleted, staleQueuedFailed);
    }

    private async Task<PublicOpenLinkResult> VerifyAndOpenLockedLinkAsync(
        DocumentLink link,
        Func<Guid, string, bool> verifyCode,
        OpaqueToken candidateSession,
        DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken cancellationToken)
    {
        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleAsync(d => d.WorkshopId == link.WorkshopId && d.Id == link.DocumentId, cancellationToken);

        if (link.LockedUntilResend)
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicOpenLinkResult(PublicOpenOutcomeKind.LockedUntilResend, version.Language, link.RecipientEmailMasked);
        }

        if (link.IsTemporarilyLocked(now))
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicOpenLinkResult(PublicOpenOutcomeKind.LockedHourly, version.Language, link.RecipientEmailMasked);
        }

        if (!verifyCode(link.Id, link.AccessCodeHash!))
        {
            return await RecordWrongCodeAsync(link, version, now, tx, cancellationToken);
        }

        var isFirstOpen = link.RecordSuccessfulOpen(now);
        var session = DocumentViewSession.Create(link.WorkshopId, link.Id, candidateSession.Hash, now);
        dbContext.DocumentViewSessions.Add(session);
        if (isFirstOpen)
        {
            dbContext.JobEvents.Add(JobEvent.RecordForJob(
                link.WorkshopId,
                link.JobId,
                JobEventKind.DocumentOpenedByCustomer,
                [new JobFieldChange("version", null, version.Version.ToString(CultureInfo.InvariantCulture))],
                memberId: null,
                now));
        }

        var photos = await LoadPhotosAsync(link.WorkshopId, version.Id, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new PublicOpenLinkResult(
            PublicOpenOutcomeKind.Opened,
            version.Language,
            link.RecipientEmailMasked,
            candidateSession.Plaintext,
            session.ExpiresAt,
            version,
            DocumentVersionStore.DeserializeContent(version),
            photos);
    }

    private async Task<PublicOpenLinkResult> RecordWrongCodeAsync(
        DocumentLink link,
        DocumentVersion version,
        DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken cancellationToken)
    {
        var outcome = link.RecordWrongCode(now, version.HasShortAccessCode);
        if (outcome is WrongCodeOutcome.LockedForHour or WrongCodeOutcome.LockedUntilResend)
        {
            var reason = outcome switch
            {
                WrongCodeOutcome.LockedForHour => "hourlyLimit",
                _ when version.HasShortAccessCode => "shortCodeLimit",
                _ => "dailyLimit",
            };
            dbContext.JobEvents.Add(JobEvent.RecordForJob(
                link.WorkshopId,
                link.JobId,
                JobEventKind.DocumentLinkLocked,
                [new JobFieldChange("reason", null, reason)],
                memberId: null,
                now));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        var publicOutcome = outcome switch
        {
            WrongCodeOutcome.LockedUntilResend => PublicOpenOutcomeKind.LockedUntilResend,
            WrongCodeOutcome.LockedForHour => PublicOpenOutcomeKind.LockedHourly,
            _ => PublicOpenOutcomeKind.WrongCode,
        };
        return new PublicOpenLinkResult(publicOutcome, version.Language, link.RecipientEmailMasked);
    }

    private async Task<int> CleanupExpiredLinksAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var totalEnded = 0;
        for (var batch = 0; batch < MaxCleanupBatchesPerRun; batch++)
        {
            var due = await ScanDueExpiredLinksAsync(now, cancellationToken);
            if (due.Count == 0)
            {
                break;
            }

            foreach (var group in due.GroupBy(x => x.WorkshopId))
            {
                totalEnded += await EndWorkshopLinksAsync(group.Key, group.Select(x => x.LinkId).ToArray(), now, cancellationToken);
            }

            if (due.Count < CleanupBatchSize)
            {
                break;
            }
        }

        return totalEnded;
    }

    private async Task<List<(Guid WorkshopId, Guid LinkId)>> ScanDueExpiredLinksAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var scanTx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.DocumentCleanupCutoffSetting, now.ToString("O")),
            ],
            cancellationToken);
        var rows = await dbContext.DocumentLinks
            .AsNoTracking()
            .Where(l => l.EndedAt == null && l.EndsAt <= now)
            .OrderBy(l => l.EndsAt)
            .Take(CleanupBatchSize)
            .Select(l => new { l.WorkshopId, l.Id })
            .ToListAsync(cancellationToken);
        await scanTx.CommitAsync(cancellationToken);
        return rows.Select(r => (r.WorkshopId, r.Id)).ToList();
    }

    private async Task<int> EndWorkshopLinksAsync(
        Guid workshopId,
        Guid[] linkIds,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var links = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == workshopId && linkIds.Contains(l.Id) && l.EndedAt == null && l.EndsAt <= now)
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        if (links.Count == 0)
        {
            await tx.CommitAsync(cancellationToken);
            return 0;
        }

        var lockedIds = links.Select(l => l.Id).ToArray();
        await dbContext.DocumentViewSessions
            .Where(s => s.WorkshopId == workshopId && lockedIds.Contains(s.LinkId))
            .ExecuteDeleteAsync(cancellationToken);

        var ended = 0;
        foreach (var link in links)
        {
            var reason = link.EndByCleanup(now);
            if (reason is null)
            {
                continue;
            }

            ended++;
            var kind = reason == DocumentLinkEndReason.Delivered
                ? JobEventKind.DocumentLinkDeletedAfterDelivery
                : JobEventKind.DocumentLinkExpired;
            var daysText = link.DeleteAfterDeliveryDays?.ToString(CultureInfo.InvariantCulture);
            IReadOnlyList<JobFieldChange> changes = reason == DocumentLinkEndReason.Delivered && daysText is not null
                ? [new JobFieldChange("days", null, daysText)]
                : [];
            dbContext.JobEvents.Add(JobEvent.RecordForJob(workshopId, link.JobId, kind, changes, memberId: null, now));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ended;
    }

    private async Task<int> CleanupExpiredSessionsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<Guid> workshopIds;
        await using (var scanTx = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            await dbContext.SetLocalConfigsAsync(
                [
                    (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                    (PostgresSessionSettings.DocumentCleanupCutoffSetting, now.ToString("O")),
                ],
                cancellationToken);
            workshopIds = await dbContext.DocumentViewSessions
                .AsNoTracking()
                .Where(s => s.ExpiresAt <= now)
                .Select(s => s.WorkshopId)
                .Distinct()
                .Take(CleanupBatchSize)
                .ToListAsync(cancellationToken);
            await scanTx.CommitAsync(cancellationToken);
        }

        var deleted = 0;
        foreach (var workshopId in workshopIds)
        {
            await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
            deleted += await dbContext.DocumentViewSessions
                .Where(s => s.WorkshopId == workshopId && s.ExpiresAt <= now)
                .ExecuteDeleteAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        return deleted;
    }

    private async Task<int> MarkStaleQueuedEmailsFailedAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var staleBefore = now - StaleQueuedEmailTimeout;
        List<(Guid WorkshopId, Guid LinkId)> stale;
        await using (var scanTx = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            await dbContext.SetLocalConfigsAsync(
                [
                    (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                    (PostgresSessionSettings.DocumentCleanupCutoffSetting, staleBefore.ToString("O")),
                ],
                cancellationToken);
            var rows = await dbContext.DocumentLinks
                .AsNoTracking()
                .Where(l => l.EndedAt == null
                    && l.CodeEmailStatus == DocumentCodeEmailStatus.Queued
                    && l.CodeQueuedAt <= staleBefore)
                .OrderBy(l => l.CodeQueuedAt)
                .Take(CleanupBatchSize)
                .Select(l => new { l.WorkshopId, l.Id })
                .ToListAsync(cancellationToken);
            stale = rows.Select(r => (r.WorkshopId, r.Id)).ToList();
            await scanTx.CommitAsync(cancellationToken);
        }

        var marked = 0;
        foreach (var group in stale.GroupBy(x => x.WorkshopId))
        {
            marked += await MarkWorkshopStaleQueuedFailedAsync(
                group.Key,
                group.Select(x => x.LinkId).ToArray(),
                staleBefore,
                now,
                cancellationToken);
        }

        return marked;
    }

    private async Task<int> MarkWorkshopStaleQueuedFailedAsync(
        Guid workshopId,
        Guid[] linkIds,
        DateTimeOffset staleBefore,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var links = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == workshopId
                && linkIds.Contains(l.Id)
                && l.EndedAt == null
                && l.CodeEmailStatus == DocumentCodeEmailStatus.Queued
                && l.CodeQueuedAt <= staleBefore)
            .ForUpdateSkipLocked()
            .LockListAsync(dbContext, cancellationToken);
        var count = 0;
        foreach (var link in links)
        {
            if (link.MarkStaleQueuedEmailFailed(staleBefore))
            {
                count++;
                dbContext.JobEvents.Add(JobEvent.RecordForJob(
                    workshopId,
                    link.JobId,
                    JobEventKind.DocumentCodeEmailFailed,
                    [new JobFieldChange("recipient", null, link.RecipientEmailMasked)],
                    memberId: null,
                    now));
            }
        }

        if (count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return count;
    }

    private Task<bool> HasActiveSessionAsync(
        Guid workshopId,
        Guid linkId,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        string.IsNullOrEmpty(sessionHash)
            ? Task.FromResult(false)
            : dbContext.DocumentViewSessions
                .AsNoTracking()
                .AnyAsync(
                    s => s.WorkshopId == workshopId && s.LinkId == linkId && s.SessionHash == sessionHash && s.ExpiresAt > now,
                    cancellationToken);

    private Task<List<DocumentPhoto>> LoadPhotosAsync(
        Guid workshopId,
        Guid documentId,
        CancellationToken cancellationToken) =>
        dbContext.DocumentPhotos
            .AsNoTracking()
            .Where(p => p.WorkshopId == workshopId && p.DocumentId == documentId)
            .OrderBy(p => p.SortOrder)
            .ToListAsync(cancellationToken);

    private Task SetTokenLookupScopeAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.DocumentLinkTokenHashSetting, tokenHash),
            ],
            cancellationToken);

    private Task SwitchToWorkshopScopeAsync(Guid workshopId, CancellationToken cancellationToken) =>
        dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, workshopId.ToString("D")),
                (PostgresSessionSettings.DocumentLinkTokenHashSetting, string.Empty),
            ],
            cancellationToken);
}
