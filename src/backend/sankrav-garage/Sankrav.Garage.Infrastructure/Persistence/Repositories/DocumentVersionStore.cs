using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Infrastructure.Persistence.JobBook;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

internal sealed class DocumentVersionStore(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
{
    internal static readonly JsonSerializerOptions ContentJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly JobQueries _jobQueries = new(dbContext);

    public async Task<ErrorOr<DocumentSnapshotSource>> LoadSnapshotSourceAsync(
        WorkshopScope scope,
        Guid jobId,
        IReadOnlyList<Guid> photoIds,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        var source = await LoadSnapshotForJobAsync(scope.WorkshopId, job, photoIds, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return source;
    }

    public async Task<ErrorOr<DocumentVersionDto?>> CheckExistingRequestKeyAsync(
        WorkshopScope scope,
        Guid requestKey,
        string requestFingerprint,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var existing = await dbContext.RequestKeys
            .AsNoTracking()
            .Where(r => r.WorkshopId == scope.WorkshopId
                && r.Scope == RequestKeyScopes.CreateDocument
                && r.Key == requestKey)
            .Select(r => new { r.ContentHash, r.ResultId })
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is null)
        {
            await tx.CommitAsync(cancellationToken);
            return (DocumentVersionDto?)null;
        }

        if (!string.Equals(existing.ContentHash, requestFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return GarageErrors.Document.RequestKeyReused;
        }

        var record = await LoadCreatedRecordAsync(scope.WorkshopId, existing.ResultId, replayed: true, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return record is null
            ? null
            : DocumentVersionDto.From(record.Version, record.Content, record.Photos.Count, pdfReady: true, record.CreatedByName, []);
    }

    public async Task<ErrorOr<CreatedDocumentVersionRecord>> CreateVersionAsync(
        CreateDocumentVersionInput input,
        CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);

        var claim = await RequestKeyLedger.ClaimAsync(
            dbContext,
            new RequestKeyClaimInput(
                scope.WorkshopId,
                RequestKeyScopes.CreateDocument,
                input.RequestKey,
                input.RequestFingerprint,
                input.CandidateDocumentId,
                input.Now),
            cancellationToken);
        if (claim.Outcome == RequestKeyClaimOutcome.Mismatch)
        {
            return GarageErrors.Document.RequestKeyReused;
        }

        if (claim.Outcome == RequestKeyClaimOutcome.Replay)
        {
            var replayed = await LoadCreatedRecordAsync(scope.WorkshopId, claim.ResultId, replayed: true, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return replayed is null ? GarageErrors.Document.NotFound : replayed;
        }

        return await SaveClaimedVersionAsync(input, tx, cancellationToken);
    }

    public async Task<ErrorOr<JobDocumentsDto>> ListJobDocumentsAsync(
        WorkshopScope scope,
        Guid jobId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        var settings = await dbContext.WorkshopDocumentSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.WorkshopId == scope.WorkshopId, cancellationToken);

        var versionDtos = await LoadJobVersionsWithLinksAsync(scope.WorkshopId, jobId, now, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        // Preserve version metadata while removing all prices, including the opening estimate.
        if (scope.Role == WorkshopRole.Mechanic && settings?.HidePricesFromMechanics == true)
        {
            versionDtos = versionDtos.Select(v => v with
            {
                Content = v.Content is null ? null : v.Content with { RoughEstimatePaise = null },
                Estimate = null,
                Completion = null,
            }).ToArray();
        }

        return new JobDocumentsDto(jobId, DocumentLanguages.Default, DocumentLinkStore.ToSettingsDto(settings), versionDtos);
    }

    public async Task<ErrorOr<LoadedDocumentForPdf>> LoadDocumentForPdfAsync(
        WorkshopScope scope,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(d => d.WorkshopId == scope.WorkshopId && d.Id == documentId, cancellationToken);
        if (version is null)
        {
            await tx.CommitAsync(cancellationToken);
            return GarageErrors.Document.NotFound;
        }

        var job = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == version.JobId, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            await tx.CommitAsync(cancellationToken);
            return GarageErrors.Document.NotFound;
        }

        // A frozen PDF cannot be redacted. Older intake receipts without a price remain available.
        var content = DeserializeContent(version);
        if (scope.Role == WorkshopRole.Mechanic
            && (version.Kind is DocumentKind.Estimate or DocumentKind.Completion || content.Intake?.RoughEstimatePaise != null)
            && await dbContext.WorkshopDocumentSettings
                .AsNoTracking()
                .AnyAsync(s => s.WorkshopId == scope.WorkshopId && s.HidePricesFromMechanics, cancellationToken))
        {
            await tx.CommitAsync(cancellationToken);
            return GarageErrors.Line.PricesHidden;
        }

        var photos = await dbContext.DocumentPhotos
            .AsNoTracking()
            .Where(p => p.WorkshopId == scope.WorkshopId && p.DocumentId == documentId)
            .OrderBy(p => p.SortOrder)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new LoadedDocumentForPdf(version, content, photos);
    }

    public async Task<LoadedDocumentForPdf?> LoadDocumentForBackgroundPdfAsync(
        Guid workshopId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(d => d.WorkshopId == workshopId && d.Id == documentId, cancellationToken);
        if (version is null)
        {
            await tx.CommitAsync(cancellationToken);
            return null;
        }

        var photos = await dbContext.DocumentPhotos
            .AsNoTracking()
            .Where(p => p.WorkshopId == workshopId && p.DocumentId == documentId)
            .OrderBy(p => p.SortOrder)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new LoadedDocumentForPdf(version, DeserializeContent(version), photos);
    }

    public async Task<IReadOnlySet<Guid>> FindSavedDocumentIdsAsync(
        Guid workshopId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var ids = documentIds.ToArray();
        var saved = await dbContext.DocumentVersions
            .AsNoTracking()
            .Where(d => d.WorkshopId == workshopId && ids.Contains(d.Id))
            .Select(d => d.Id)
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return saved.ToHashSet();
    }

    internal static FrozenDocumentContent DeserializeContent(DocumentVersion version) =>
        version.Kind switch
        {
            DocumentKind.Estimate => FrozenDocumentContent.ForEstimate(Read<EstimateContentV1>(version.ContentJson)),
            DocumentKind.Completion => FrozenDocumentContent.ForCompletion(Read<CompletionContentV1>(version.ContentJson)),
            _ => FrozenDocumentContent.ForIntake(Read<IntakeReceiptContentV1>(version.ContentJson)),
        };

    private static T Read<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, ContentJsonOptions)
        ?? throw new InvalidOperationException("Stored document content could not be read.");

    private async Task<ErrorOr<CreatedDocumentVersionRecord>> SaveClaimedVersionAsync(
        CreateDocumentVersionInput input,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == scope.WorkshopId && j.Id == input.JobId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        if (job.Revision != input.ExpectedRevision)
        {
            return JobConflicts.RevisionConflict(await _jobQueries.BuildDetailAsync(scope, job, cancellationToken));
        }

        if (job.IsWorkComplete)
        {
            return GarageErrors.Job.Closed;
        }

        var sourceResult = await LoadSnapshotForJobAsync(scope.WorkshopId, job, input.PhotoIds, cancellationToken);
        if (sourceResult.IsError)
        {
            return sourceResult.Errors;
        }

        var (version, content) = await BuildNewVersionAsync(input, job, sourceResult.Value, cancellationToken);
        dbContext.DocumentVersions.Add(version);
        dbContext.DocumentPhotos.AddRange(input.CopiedPhotos);
        await dbContext.SaveChangesAsync(cancellationToken);

        var creatorName = await LoadMemberNameAsync(scope.WorkshopId, scope.MemberId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new CreatedDocumentVersionRecord(
            version,
            FrozenDocumentContent.ForIntake(content),
            input.CopiedPhotos,
            creatorName,
            Replayed: false);
    }

    private async Task<(DocumentVersion Version, IntakeReceiptContentV1 Content)> BuildNewVersionAsync(
        CreateDocumentVersionInput input,
        Job job,
        DocumentSnapshotSource source,
        CancellationToken cancellationToken)
    {
        var content = IntakeReceiptContentV1.Build(source.Workshop, job, source.Intake, source.ChosenPhotos);
        var contentJson = JsonSerializer.Serialize(content, ContentJsonOptions);
        var contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contentJson)));
        var maxVersion = await dbContext.DocumentVersions
            .AsNoTracking()
            .Where(d => d.WorkshopId == input.Scope.WorkshopId && d.JobId == job.Id && d.Kind == input.Kind)
            .Select(d => (int?)d.Version)
            .MaxAsync(cancellationToken) ?? 0;

        var version = DocumentVersion.Create(new DocumentVersionCreateInput(
            input.CandidateDocumentId,
            input.Scope.WorkshopId,
            job.Id,
            input.Kind,
            maxVersion + 1,
            IntakeReceiptContentV1.CurrentSchemaVersion,
            contentJson,
            contentHash,
            input.Language,
            input.Scope.MemberId,
            input.Now));
        return (version, content);
    }

    private async Task<DocumentVersionDto[]> LoadJobVersionsWithLinksAsync(
        Guid workshopId,
        Guid jobId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var versions = await (
            from d in dbContext.DocumentVersions.AsNoTracking()
            join m in dbContext.WorkshopMembers.AsNoTracking()
                on new { d.WorkshopId, Id = d.CreatedBy } equals new { m.WorkshopId, m.Id }
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where d.WorkshopId == workshopId && d.JobId == jobId
            orderby d.Version descending, d.CreatedAt descending
            select new { Version = d, CreatorName = u.DisplayName })
            .ToListAsync(cancellationToken);

        if (versions.Count == 0)
        {
            return [];
        }

        var docIds = versions.Select(v => v.Version.Id).ToArray();
        var photoCounts = await dbContext.DocumentPhotos
            .AsNoTracking()
            .Where(p => p.WorkshopId == workshopId && docIds.Contains(p.DocumentId))
            .GroupBy(p => p.DocumentId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        var links = await (
            from l in dbContext.DocumentLinks.AsNoTracking()
            join m in dbContext.WorkshopMembers.AsNoTracking()
                on new { l.WorkshopId, Id = l.CreatedBy } equals new { m.WorkshopId, m.Id }
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where l.WorkshopId == workshopId && docIds.Contains(l.DocumentId)
            orderby l.CreatedAt descending
            select new { Link = l, CreatorName = u.DisplayName })
            .ToListAsync(cancellationToken);
        var linksByDoc = links.ToLookup(x => x.Link.DocumentId, x => DocumentLinkStore.ToLinkDto(x.Link, x.CreatorName, now));

        return versions.Select(v => DocumentVersionDto.From(
            v.Version,
            DeserializeContent(v.Version),
            photoCounts.GetValueOrDefault(v.Version.Id),
            pdfReady: true,
            v.CreatorName,
            linksByDoc[v.Version.Id].ToArray())).ToArray();
    }

    private async Task<ErrorOr<DocumentSnapshotSource>> LoadSnapshotForJobAsync(
        Guid workshopId,
        Job job,
        IReadOnlyList<Guid> photoIds,
        CancellationToken cancellationToken)
    {
        var workshop = await dbContext.Workshops.AsNoTracking().SingleAsync(w => w.Id == workshopId, cancellationToken);
        var intake = await dbContext.JobIntakes
            .AsNoTracking()
            .SingleAsync(i => i.WorkshopId == workshopId && i.JobId == job.Id, cancellationToken);

        var chosen = new List<JobPhoto>(photoIds.Count);
        if (photoIds.Count > 0)
        {
            var idArray = photoIds.ToArray();
            var photosById = await dbContext.JobPhotos
                .AsNoTracking()
                .Where(p => p.WorkshopId == workshopId
                    && p.JobId == job.Id
                    && p.RemovedAt == null
                    && p.PurgedAt == null
                    && idArray.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, cancellationToken);
            foreach (var id in photoIds)
            {
                if (!photosById.TryGetValue(id, out var photo))
                {
                    return GarageErrors.Document.PhotoNotFound;
                }

                chosen.Add(photo);
            }
        }

        return new DocumentSnapshotSource(workshop, job, intake, chosen);
    }

    private async Task<CreatedDocumentVersionRecord?> LoadCreatedRecordAsync(
        Guid workshopId,
        Guid documentId,
        bool replayed,
        CancellationToken cancellationToken)
    {
        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(d => d.WorkshopId == workshopId && d.Id == documentId, cancellationToken);
        if (version is null)
        {
            return null;
        }

        var photos = await dbContext.DocumentPhotos
            .AsNoTracking()
            .Where(p => p.WorkshopId == workshopId && p.DocumentId == documentId)
            .OrderBy(p => p.SortOrder)
            .ToListAsync(cancellationToken);
        var creatorName = await LoadMemberNameAsync(workshopId, version.CreatedBy, cancellationToken);
        return new CreatedDocumentVersionRecord(version, DeserializeContent(version), photos, creatorName, replayed);
    }

    private Task<string> LoadMemberNameAsync(Guid workshopId, Guid memberId, CancellationToken cancellationToken) =>
        (from m in dbContext.WorkshopMembers.AsNoTracking()
         join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
         where m.WorkshopId == workshopId && m.Id == memberId
         select u.DisplayName)
        .SingleAsync(cancellationToken);
}
