using ErrorOr;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Documents.Messages;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Documents.Handlers;

public sealed record PreviewDocumentQuery(
    Guid JobId,
    DocumentKind Kind,
    int? ExpectedRevision,
    string? Language,
    IReadOnlyList<Guid> PhotoIds);

public sealed class PreviewDocumentQueryValidator : AbstractValidator<PreviewDocumentQuery>
{
    public PreviewDocumentQueryValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.PhotoIds).NotNull().Must(ids => ids.Count <= JobPhoto.MaxPhotosPerJob);
    }
}

public sealed class PreviewDocumentQueryHandler(
    IDocumentPersistence persistence,
    IJobPersistence jobPersistence,
    IPhotoBlobStore photoBlobStore,
    ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<DocumentPreviewDto>> Handle(
        PreviewDocumentQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Kind != DocumentKind.Intake)
        {
            return GarageErrors.Document.InvalidKind;
        }

        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var photoIds = query.PhotoIds.Distinct().ToArray();
        var loaded = await persistence.LoadSnapshotSourceAsync(scope.Value, query.JobId, photoIds, cancellationToken);
        if (loaded.IsError)
        {
            return loaded.Errors;
        }

        var source = loaded.Value;
        if (query.ExpectedRevision.HasValue && source.Job.Revision != query.ExpectedRevision.Value)
        {
            var current = await jobPersistence.GetJobAsync(scope.Value, query.JobId, cancellationToken);
            return current.IsError ? GarageErrors.Job.RevisionConflict : JobConflicts.RevisionConflict(current.Value);
        }

        var rawLanguage = string.IsNullOrWhiteSpace(query.Language) ? DocumentLanguages.Default : query.Language;
        if (!DocumentLanguages.TryNormalize(rawLanguage, out var language))
        {
            return GarageErrors.Document.InvalidLanguage;
        }

        var content = IntakeReceiptContentV1.Build(source.Workshop, source.Job, source.Intake, source.ChosenPhotos);
        var photos = new List<DocumentPreviewPhotoDto>(source.ChosenPhotos.Count);
        foreach (var photo in source.ChosenPhotos)
        {
            var key = PhotoBlobKeys.Photo(scope.Value.WorkshopId, source.Job.Id, photo.Id);
            Uri url;
            try
            {
                url = await photoBlobStore.CreateReadLinkAsync(key, photoBlobStore.ReadLinkLifetime, cancellationToken);
            }
            catch (PhotoStorageUnavailableException)
            {
                return GarageErrors.Document.StorageUnavailable;
            }

            photos.Add(new DocumentPreviewPhotoDto(photo.Id, photo.Kind, photo.TakenAt, photo.Width, photo.Height, url));
        }

        return new DocumentPreviewDto(
            query.Kind,
            source.Job.Revision,
            IntakeReceiptContentV1.CurrentSchemaVersion,
            language,
            content,
            photos);
    }
}

public sealed record CreateDocumentVersionCommand(
    Guid JobId,
    DocumentKind Kind,
    int ExpectedRevision,
    Guid RequestKey,
    string? Language,
    IReadOnlyList<Guid> PhotoIds);

public sealed class CreateDocumentVersionCommandValidator : AbstractValidator<CreateDocumentVersionCommand>
{
    public CreateDocumentVersionCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThanOrEqualTo(1);
        RuleFor(x => x.RequestKey).NotEmpty();
        RuleFor(x => x.PhotoIds).NotNull().Must(ids => ids.Count <= JobPhoto.MaxPhotosPerJob);
    }
}

public sealed partial class CreateDocumentVersionCommandHandler(
    IDocumentPersistence persistence,
    IJobPersistence jobPersistence,
    IDocumentBlobStore blobStore,
    IDocumentRenderer renderer,
    IMessageBus bus,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider,
    ILogger<CreateDocumentVersionCommandHandler> logger)
{
    private const string JpegContentType = "image/jpeg";

    public async Task<ErrorOr<CreateDocumentResult>> Handle(
        CreateDocumentVersionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Kind != DocumentKind.Intake)
        {
            return GarageErrors.Document.InvalidKind;
        }

        var scopeResult = currentStaff.ResolveWorkshopScope();
        if (scopeResult.IsError)
        {
            return scopeResult.Errors;
        }

        var scope = scopeResult.Value;
        var photoIds = command.PhotoIds.Distinct().ToArray();
        var loaded = await persistence.LoadSnapshotSourceAsync(scope, command.JobId, photoIds, cancellationToken);
        if (loaded.IsError)
        {
            return loaded.Errors;
        }

        var source = loaded.Value;
        var rawLanguage = string.IsNullOrWhiteSpace(command.Language) ? DocumentLanguages.Default : command.Language;
        if (!DocumentLanguages.TryNormalize(rawLanguage, out var language))
        {
            return GarageErrors.Document.InvalidLanguage;
        }

        var fingerprint = RequestFingerprint.Compute(
            RequestKeyScopes.CreateDocument,
            new { command.JobId, command.Kind, command.ExpectedRevision, language, PhotoIds = photoIds });
        var existing = await persistence.CheckExistingRequestKeyAsync(scope, command.RequestKey, fingerprint, cancellationToken);
        if (existing.IsError)
        {
            return existing.Errors;
        }

        if (existing.Value is not null)
        {
            var pdfExists = await CheckPdfExistsAsync(scope.WorkshopId, command.JobId, existing.Value.Id, cancellationToken);
            return new CreateDocumentResult(existing.Value with { PdfReady = pdfExists }, Replayed: true);
        }

        if (source.Job.Revision != command.ExpectedRevision)
        {
            var current = await jobPersistence.GetJobAsync(scope, command.JobId, cancellationToken);
            return current.IsError ? GarageErrors.Job.RevisionConflict : JobConflicts.RevisionConflict(current.Value);
        }

        return await CopySaveAndRenderAsync(scope, command, source, language, fingerprint, cancellationToken);
    }

    private async Task<ErrorOr<CreateDocumentResult>> CopySaveAndRenderAsync(
        WorkshopScope scope,
        CreateDocumentVersionCommand command,
        DocumentSnapshotSource source,
        string language,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var photoIds = source.ChosenPhotos.Select(p => p.Id).ToArray();
        var candidateId = Guid.NewGuid();
        var copyResult = await CopyPhotosAsync(scope.WorkshopId, source.Job.Id, candidateId, source.ChosenPhotos, cancellationToken);
        if (copyResult.IsError)
        {
            return copyResult.Errors;
        }

        var (copiedPhotos, cachedBytes) = copyResult.Value;
        var created = await persistence.CreateVersionAsync(
            new CreateDocumentVersionInput(
                scope,
                command.JobId,
                command.Kind,
                command.ExpectedRevision,
                command.RequestKey,
                fingerprint,
                candidateId,
                language,
                photoIds,
                copiedPhotos,
                timeProvider.GetUtcNow()),
            cancellationToken);
        if (created.IsError)
        {
            await DeleteCopiedPhotosBestEffortAsync(copiedPhotos);
            return created.Errors;
        }

        var record = created.Value;
        if (record.Replayed)
        {
            await DeleteCopiedPhotosBestEffortAsync(copiedPhotos);
            var alreadyExists = await CheckPdfExistsAsync(
                record.Version.WorkshopId,
                record.Version.JobId,
                record.Version.Id,
                cancellationToken);
            if (alreadyExists)
            {
                return new CreateDocumentResult(ToDto(record, pdfReady: true), Replayed: true);
            }
        }

        var pdfReady = await RenderPdfOrQueueRetryAsync(record, cachedBytes, cancellationToken);
        return new CreateDocumentResult(ToDto(record, pdfReady), record.Replayed);
    }

    private async Task<ErrorOr<(List<DocumentPhoto> Photos, Dictionary<Guid, byte[]> Bytes)>> CopyPhotosAsync(
        Guid workshopId,
        Guid jobId,
        Guid documentId,
        IReadOnlyList<JobPhoto> chosenPhotos,
        CancellationToken cancellationToken)
    {
        var copied = new List<DocumentPhoto>(chosenPhotos.Count);
        var cachedBytes = new Dictionary<Guid, byte[]>(chosenPhotos.Count);
        try
        {
            for (var i = 0; i < chosenPhotos.Count; i++)
            {
                var photo = chosenPhotos[i];
                var sourceKey = PhotoBlobKeys.Photo(workshopId, jobId, photo.Id);
                var destKey = DocumentBlobKeys.Photo(workshopId, jobId, documentId, photo.Id);
                var bytes = await blobStore.DownloadBytesAsync(sourceKey, cancellationToken);
                await blobStore.PutIfAbsentAsync(destKey, bytes, JpegContentType, photo.ContentHash, cancellationToken);
                copied.Add(DocumentPhoto.Create(
                    new DocumentPhotoCreateInput(workshopId, documentId, photo.Id, i, destKey, photo.ContentHash, bytes.Length)));
                cachedBytes[photo.Id] = bytes;
            }

            return (copied, cachedBytes);
        }
        catch (PhotoStorageUnavailableException)
        {
            await DeleteCopiedPhotosBestEffortAsync(copied);
            return GarageErrors.Document.StorageUnavailable;
        }
    }

    private async Task<bool> RenderPdfOrQueueRetryAsync(
        CreatedDocumentVersionRecord record,
        Dictionary<Guid, byte[]> cachedBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            var loadedForPdf = new LoadedDocumentForPdf(record.Version, record.Content, record.Photos);
            await DocumentPdfHelper.RenderAndStoreAsync(
                loadedForPdf,
                blobStore,
                renderer,
                record.Replayed ? null : cachedBytes,
                cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogInitialPdfRenderFailed(logger, ex.GetType().Name);
            await bus.PublishAsync(new RenderDocumentPdfMessage(record.Version.WorkshopId, record.Version.Id));
            return false;
        }
    }

    private async Task<bool> CheckPdfExistsAsync(
        Guid workshopId,
        Guid jobId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var key = DocumentBlobKeys.Pdf(workshopId, jobId, documentId);
            return await blobStore.ExistsAsync(key, cancellationToken);
        }
        catch (PhotoStorageUnavailableException)
        {
            return false;
        }
    }

    private async Task DeleteCopiedPhotosBestEffortAsync(List<DocumentPhoto> copiedPhotos)
    {
        if (copiedPhotos.Count == 0)
        {
            return;
        }

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (var photo in copiedPhotos)
        {
            try
            {
                await blobStore.DeleteIfExistsAsync(photo.BlobPath, timeoutCts.Token);
            }
            catch (Exception ex) when (ex is PhotoStorageUnavailableException or OperationCanceledException)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    var failureType = ex.GetType().Name;
                    LogOrphanCleanupDeferred(logger, failureType);
                }
            }
        }
    }

    private static DocumentVersionDto ToDto(CreatedDocumentVersionRecord record, bool pdfReady) =>
        new(
            record.Version.Id,
            record.Version.JobId,
            record.Version.Kind,
            record.Version.Version,
            record.Version.SchemaVersion,
            record.Version.Language,
            record.Content,
            record.Photos.Count,
            pdfReady,
            record.Version.CreatedAt,
            record.CreatedByName,
            []);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Initial PDF render failed with {FailureType}; queued background retry.")]
    private static partial void LogInitialPdfRenderFailed(ILogger logger, string failureType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Best-effort delete of unreferenced document photo deferred ({FailureType}).")]
    private static partial void LogOrphanCleanupDeferred(ILogger logger, string failureType);
}

public sealed record ListJobDocumentsQuery(Guid JobId);

public sealed class ListJobDocumentsQueryHandler(
    IDocumentPersistence persistence,
    IDocumentBlobStore blobStore,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobDocumentsDto>> Handle(ListJobDocumentsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var loaded = await persistence.ListJobDocumentsAsync(scope.Value, query.JobId, timeProvider.GetUtcNow(), cancellationToken);
        if (loaded.IsError || loaded.Value.Versions.Count == 0)
        {
            return loaded;
        }

        var workshopId = scope.Value.WorkshopId;
        var resolved = await Task.WhenAll(loaded.Value.Versions.Select(async version =>
        {
            var pdfReady = await CheckPdfReadyAsync(workshopId, version.JobId, version.Id, cancellationToken);
            return version with { PdfReady = pdfReady };
        }));

        return loaded.Value with { Versions = resolved };
    }

    private async Task<bool> CheckPdfReadyAsync(
        Guid workshopId,
        Guid jobId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await blobStore.ExistsAsync(DocumentBlobKeys.Pdf(workshopId, jobId, documentId), cancellationToken);
        }
        catch (PhotoStorageUnavailableException)
        {
            return false;
        }
    }
}

public sealed record GetDocumentPdfQuery(Guid DocumentId);

public sealed partial class GetDocumentPdfQueryHandler(
    IDocumentPersistence persistence,
    IDocumentBlobStore blobStore,
    IDocumentRenderer renderer,
    ICurrentStaffContext currentStaff,
    ILogger<GetDocumentPdfQueryHandler> logger)
{
    public async Task<ErrorOr<DocumentPdfResult>> Handle(GetDocumentPdfQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var loaded = await persistence.LoadDocumentForPdfAsync(scope.Value, query.DocumentId, cancellationToken);
        if (loaded.IsError)
        {
            return loaded.Errors;
        }

        var doc = loaded.Value;
        var fileName = DocumentPdfHelper.BuildFileName(doc.Version, doc.Content);
        var key = DocumentBlobKeys.Pdf(doc.Version.WorkshopId, doc.Version.JobId, doc.Version.Id);
        try
        {
            var stored = await blobStore.TryDownloadBytesAsync(key, cancellationToken);
            if (stored is not null)
            {
                return new DocumentPdfResult(stored, fileName);
            }

            var rendered = await DocumentPdfHelper.RenderAndStoreAsync(doc, blobStore, renderer, null, cancellationToken);
            return new DocumentPdfResult(rendered, fileName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPdfUnavailable(logger, ex.GetType().Name);
            return GarageErrors.Document.PdfNotReady;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Staff PDF download unavailable due to {FailureType}.")]
    private static partial void LogPdfUnavailable(ILogger logger, string failureType);
}
