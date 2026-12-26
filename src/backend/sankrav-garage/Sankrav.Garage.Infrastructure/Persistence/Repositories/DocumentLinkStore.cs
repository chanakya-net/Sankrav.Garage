using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Documents;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

internal sealed class DocumentLinkStore(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    DocumentMessageLookup messages)
{
    public async Task<WorkshopDocumentSettingsDto> GetSettingsAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var settings = await dbContext.WorkshopDocumentSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.WorkshopId == workshopId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToSettingsDto(settings);
    }

    /// <summary>
    /// The first save for a workshop inserts the settings row. Two first saves at once (or one racing a Stage 5 work
    /// settings save on the same row) meet on the primary key; the loser starts again, finds the row and locks it.
    /// </summary>
    public Task<ErrorOr<WorkshopDocumentSettingsDto>> UpdateSettingsAsync(
        Guid workshopId,
        int linkDefaultDays,
        bool deleteAfterDeliveryDefault,
        int deleteAfterDeliveryDays,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        FirstInsertRetry.RunAsync(
            dbContext,
            () => SaveSettingsAsync(
                workshopId,
                linkDefaultDays,
                deleteAfterDeliveryDefault,
                deleteAfterDeliveryDays,
                now,
                cancellationToken));

    private async Task<ErrorOr<WorkshopDocumentSettingsDto>> SaveSettingsAsync(
        Guid workshopId,
        int linkDefaultDays,
        bool deleteAfterDeliveryDefault,
        int deleteAfterDeliveryDays,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var existing = await dbContext.WorkshopDocumentSettings
            .Where(s => s.WorkshopId == workshopId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (existing is null)
        {
            var created = WorkshopDocumentSettings.Create(
                workshopId,
                linkDefaultDays,
                deleteAfterDeliveryDefault,
                deleteAfterDeliveryDays,
                now);
            if (created.IsError)
            {
                return created.Errors;
            }

            dbContext.WorkshopDocumentSettings.Add(created.Value);
            existing = created.Value;
        }
        else
        {
            var updated = existing.Update(linkDefaultDays, deleteAfterDeliveryDefault, deleteAfterDeliveryDays, now);
            if (updated.IsError)
            {
                return updated.Errors;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToSettingsDto(existing);
    }

    public async Task<ErrorOr<DocumentLinkCodeRecord>> CreateLinkAsync(
        CreateDocumentLinkPersistenceInput input,
        CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(d => d.WorkshopId == scope.WorkshopId && d.Id == input.DocumentId, cancellationToken);
        if (version is null)
        {
            return GarageErrors.Document.NotFound;
        }

        // Saving the email changes the customer, which work complete freezes: the shared lock keeps completion
        // waiting until this commits, and a completed job refuses the change (the link alone is still allowed).
        var savesEmail = input.SaveEmailToCustomer && !string.IsNullOrWhiteSpace(input.RecipientEmail);
        var jobs = dbContext.Jobs.Where(j => j.WorkshopId == scope.WorkshopId && j.Id == version.JobId);
        var job = savesEmail
            ? await jobs.ForShare().LockSingleOrDefaultAsync(dbContext, cancellationToken)
            : await jobs.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (job is null)
        {
            return GarageErrors.Document.NotFound;
        }

        if (savesEmail && job.IsWorkComplete)
        {
            return GarageErrors.Job.Closed;
        }

        var deliveredAt = job.WorkStatus == JobWorkStatus.Delivered ? job.ClosedAt : null;

        var whatsApp = await messages.FindAsync(version, input.RecipientEmail, savesEmail, cancellationToken);

        var linkResult = DocumentLink.Create(new DocumentLinkCreateInput(
            input.LinkId,
            scope.WorkshopId,
            version.Id,
            version.JobId,
            input.TokenHash,
            input.RecipientEmail,
            version.HasShortAccessCode ? input.AccessCodes.ShortCode : input.AccessCodes.LongCode,
            input.ExpiresInDays,
            input.DeleteAfterDeliveryDays,
            scope.MemberId,
            input.Now,
            deliveredAt)
        {
            MessagePhone = whatsApp?.PhoneNumber,
        });
        if (linkResult.IsError)
        {
            return linkResult.Errors;
        }

        var link = linkResult.Value;
        dbContext.DocumentLinks.Add(link);

        if (savesEmail)
        {
            var saved = await SaveEmailToCustomerAsync(scope, job.CustomerId, link.RecipientEmail, input.Now, cancellationToken);
            if (saved.IsError)
            {
                return saved.Errors;
            }
        }

        var workshop = await dbContext.Workshops
            .AsNoTracking()
            .Where(w => w.Id == scope.WorkshopId)
            .Select(w => new { w.Name, w.TimeZone })
            .SingleAsync(cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new DocumentLinkCodeRecord(link, workshop.Name, workshop.TimeZone, version) { WhatsApp = whatsApp };
    }

    private async Task<ErrorOr<Success>> SaveEmailToCustomerAsync(
        WorkshopScope scope,
        Guid customerId,
        string? email,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var customer = await dbContext.Customers
            .Where(c => c.WorkshopId == scope.WorkshopId && c.Id == customerId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (customer is null)
        {
            return Result.Success;
        }

        var before = (customer.Name, customer.Phone, customer.Email);
        var emailUpdate = customer.UpdateEmail(email, now);
        if (emailUpdate.IsError)
        {
            return emailUpdate.Errors;
        }

        // Recorded like an edit on the customer screen, so a later approval request sees who set this email.
        await CustomerChangeLog.RecordAsync(
            dbContext,
            CustomerChange.Diff(customer, before, scope.MemberId, now),
            cancellationToken);
        return Result.Success;
    }

    public async Task<ErrorOr<Success>> RecordLinkSharedAsync(
        WorkshopScope scope,
        Guid linkId,
        string channel,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var link = await dbContext.DocumentLinks
            .AsNoTracking()
            .SingleOrDefaultAsync(l => l.WorkshopId == scope.WorkshopId && l.Id == linkId, cancellationToken);
        if (link is null)
        {
            return GarageErrors.DocumentLink.NotFound;
        }

        dbContext.JobEvents.Add(JobEvent.RecordForJob(
            scope.WorkshopId,
            link.JobId,
            JobEventKind.DocumentLinkShared,
            [
                new JobFieldChange("method", null, channel),
                new JobFieldChange("recipient", null, link.RecipientEmailMasked),
                new JobFieldChange("endsAt", null, link.EndsAt.ToString("O")),
            ],
            scope.MemberId,
            now));
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    public async Task<ErrorOr<DocumentLinkCodeRecord>> ResendAccessCodeAsync(
        WorkshopScope scope,
        Guid linkId,
        AccessCodeHashes newCodes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var link = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == scope.WorkshopId && l.Id == linkId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (link is null)
        {
            return GarageErrors.DocumentLink.NotFound;
        }

        var version = await dbContext.DocumentVersions.AsNoTracking()
            .SingleAsync(d => d.WorkshopId == scope.WorkshopId && d.Id == link.DocumentId, cancellationToken);
        var whatsApp = await messages.FindAsync(version, link.RecipientEmail, link.IsSentByMessage, cancellationToken);
        var replaced = link.ReplaceAccessCode(
            version.HasShortAccessCode ? newCodes.ShortCode : newCodes.LongCode, now, whatsApp?.PhoneNumber);
        if (replaced.IsError)
        {
            return replaced.Errors;
        }

        await dbContext.DocumentViewSessions
            .Where(s => s.WorkshopId == scope.WorkshopId && s.LinkId == link.Id)
            .ExecuteDeleteAsync(cancellationToken);

        dbContext.JobEvents.Add(JobEvent.RecordForJob(
            scope.WorkshopId,
            link.JobId,
            JobEventKind.DocumentCodeResent,
            [new JobFieldChange("recipient", null, link.RecipientEmailMasked)],
            scope.MemberId,
            now));

        var workshop = await dbContext.Workshops.AsNoTracking()
            .Where(w => w.Id == scope.WorkshopId)
            .Select(w => new { w.Name, w.TimeZone })
            .SingleAsync(cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new DocumentLinkCodeRecord(link, workshop.Name, workshop.TimeZone, version) { WhatsApp = whatsApp };
    }

    public async Task<ErrorOr<Success>> RevokeLinkAsync(
        WorkshopScope scope,
        Guid linkId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var link = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == scope.WorkshopId && l.Id == linkId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (link is null)
        {
            return GarageErrors.DocumentLink.NotFound;
        }

        if (link.Revoke(now))
        {
            await dbContext.DocumentViewSessions
                .Where(s => s.WorkshopId == scope.WorkshopId && s.LinkId == link.Id)
                .ExecuteDeleteAsync(cancellationToken);

            dbContext.JobEvents.Add(JobEvent.RecordForJob(
                scope.WorkshopId,
                link.JobId,
                JobEventKind.DocumentLinkRevoked,
                [new JobFieldChange("recipient", null, link.RecipientEmailMasked)],
                scope.MemberId,
                now));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    public async Task RecordCodeEmailResultAsync(
        Guid workshopId,
        Guid linkId,
        string expectedAccessCodeHash,
        bool succeeded,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var link = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == workshopId && l.Id == linkId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (link is null)
        {
            await tx.CommitAsync(cancellationToken);
            return;
        }

        var changed = succeeded
            ? link.MarkCodeEmailSent(expectedAccessCodeHash, now)
            : link.MarkCodeEmailFailed(expectedAccessCodeHash);
        if (changed)
        {
            dbContext.JobEvents.Add(JobEvent.RecordForJob(
                workshopId,
                link.JobId,
                succeeded ? JobEventKind.DocumentCodeEmailed : JobEventKind.DocumentCodeEmailFailed,
                [new JobFieldChange("recipient", null, link.RecipientEmailMasked)],
                memberId: null,
                now));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    public async Task<bool> FallBackToEmailAsync(
        Guid workshopId,
        Guid linkId,
        string expectedAccessCodeHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var link = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == workshopId && l.Id == linkId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        var changed = link?.FallBackToEmail(expectedAccessCodeHash, now) ?? false;
        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return changed;
    }

    public async Task<int> ShortenLinksOnJobDeliveredAsync(
        Guid workshopId,
        Guid jobId,
        DateTimeOffset deliveredAt,
        CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is not null)
        {
            return await ShortenLinksCoreAsync(workshopId, jobId, deliveredAt, cancellationToken);
        }

        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var shortened = await ShortenLinksCoreAsync(workshopId, jobId, deliveredAt, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return shortened;
    }

    internal static WorkshopDocumentSettingsDto ToSettingsDto(WorkshopDocumentSettings? settings) =>
        settings is null
            ? new WorkshopDocumentSettingsDto(
                WorkshopDocumentSettings.DefaultLinkDays,
                WorkshopDocumentSettings.DefaultDeleteAfterDelivery,
                WorkshopDocumentSettings.DefaultDeleteAfterDeliveryDays)
            : new WorkshopDocumentSettingsDto(
                settings.LinkDefaultDays,
                settings.DeleteAfterDeliveryDefault,
                settings.DeleteAfterDeliveryDays);

    internal static DocumentLinkDto ToLinkDto(DocumentLink link, string creatorName, DateTimeOffset now)
    {
        var effectiveEndReason = link.EndReason;
        if (effectiveEndReason is null && link.EndedAt is null && link.EndsAt <= now)
        {
            effectiveEndReason = link.DeleteAfterDeliveryDays.HasValue && link.EndsAt < link.ExpiresAt
                ? DocumentLinkEndReason.Delivered
                : DocumentLinkEndReason.Expired;
        }

        return new(
            link.Id,
            link.DocumentId,
            link.RecipientEmailMasked,
            link.CodeEmailStatus,
            link.CodeSentAt,
            link.IsLocked(now),
            link.LockedUntilResend,
            link.LockedUntil,
            link.ExpiresAt,
            link.DeleteAfterDeliveryDays,
            link.EndsAt,
            link.RevokedAt,
            link.EndedAt,
            effectiveEndReason,
            link.CreatedAt,
            creatorName);
    }

    private async Task<int> ShortenLinksCoreAsync(
        Guid workshopId,
        Guid jobId,
        DateTimeOffset deliveredAt,
        CancellationToken cancellationToken)
    {
        var links = await dbContext.DocumentLinks
            .Where(l => l.WorkshopId == workshopId
                && l.JobId == jobId
                && l.EndedAt == null
                && l.RevokedAt == null
                && l.DeleteAfterDeliveryDays != null)
            .ForUpdate()
            .LockListAsync(dbContext, cancellationToken);

        var shortened = 0;
        foreach (var link in links)
        {
            if (link.ApplyJobDelivered(deliveredAt))
            {
                shortened++;
            }
        }

        if (shortened > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return shortened;
    }
}
