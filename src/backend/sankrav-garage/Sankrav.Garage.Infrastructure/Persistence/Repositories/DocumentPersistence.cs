using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Persistence facade for Stage 4 shared documents. Delegates to focused internal stores so each
/// class stays cohesive and well within coupling and size limits.
/// </summary>
public sealed class DocumentPersistence(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    ICustomerMessaging messaging,
    IMessageTemplateCatalog templates) : IDocumentPersistence
{
    private readonly DocumentVersionStore _versions = new(dbContext, lockTimeouts);
    private readonly DocumentLinkStore _links = new(dbContext, lockTimeouts, new DocumentMessageLookup(dbContext, messaging, templates));
    private readonly PublicDocumentStore _publicDocs = new(dbContext, lockTimeouts);

    public Task<WorkshopDocumentSettingsDto> GetSettingsAsync(Guid workshopId, CancellationToken cancellationToken) =>
        _links.GetSettingsAsync(workshopId, cancellationToken);

    public Task<ErrorOr<WorkshopDocumentSettingsDto>> UpdateSettingsAsync(
        Guid workshopId,
        int linkDefaultDays,
        bool deleteAfterDeliveryDefault,
        int deleteAfterDeliveryDays,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _links.UpdateSettingsAsync(
            workshopId,
            linkDefaultDays,
            deleteAfterDeliveryDefault,
            deleteAfterDeliveryDays,
            now,
            cancellationToken);

    public Task<ErrorOr<DocumentSnapshotSource>> LoadSnapshotSourceAsync(
        WorkshopScope scope,
        Guid jobId,
        IReadOnlyList<Guid> photoIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(photoIds);
        return _versions.LoadSnapshotSourceAsync(scope, jobId, photoIds, cancellationToken);
    }

    public Task<ErrorOr<DocumentVersionDto?>> CheckExistingRequestKeyAsync(
        WorkshopScope scope,
        Guid requestKey,
        string requestFingerprint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return _versions.CheckExistingRequestKeyAsync(scope, requestKey, requestFingerprint, cancellationToken);
    }

    public Task<ErrorOr<CreatedDocumentVersionRecord>> CreateVersionAsync(
        CreateDocumentVersionInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return _versions.CreateVersionAsync(input, cancellationToken);
    }

    public Task<ErrorOr<JobDocumentsDto>> ListJobDocumentsAsync(
        WorkshopScope scope,
        Guid jobId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return _versions.ListJobDocumentsAsync(scope, jobId, now, cancellationToken);
    }

    public Task<ErrorOr<LoadedDocumentForPdf>> LoadDocumentForPdfAsync(
        WorkshopScope scope,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return _versions.LoadDocumentForPdfAsync(scope, documentId, cancellationToken);
    }

    public Task<LoadedDocumentForPdf?> LoadDocumentForBackgroundPdfAsync(
        Guid workshopId,
        Guid documentId,
        CancellationToken cancellationToken) =>
        _versions.LoadDocumentForBackgroundPdfAsync(workshopId, documentId, cancellationToken);

    public Task<ErrorOr<DocumentLinkCodeRecord>> CreateLinkAsync(
        CreateDocumentLinkPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return _links.CreateLinkAsync(input, cancellationToken);
    }

    public Task<ErrorOr<Success>> RecordLinkSharedAsync(
        WorkshopScope scope,
        Guid linkId,
        string channel,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return _links.RecordLinkSharedAsync(scope, linkId, channel, now, cancellationToken);
    }

    public Task<ErrorOr<DocumentLinkCodeRecord>> ResendAccessCodeAsync(
        WorkshopScope scope,
        Guid linkId,
        AccessCodeHashes newCodes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(newCodes);
        return _links.ResendAccessCodeAsync(scope, linkId, newCodes, now, cancellationToken);
    }

    public Task<ErrorOr<Success>> RevokeLinkAsync(
        WorkshopScope scope,
        Guid linkId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return _links.RevokeLinkAsync(scope, linkId, now, cancellationToken);
    }

    public Task RecordCodeEmailResultAsync(
        Guid workshopId,
        Guid linkId,
        string expectedAccessCodeHash,
        bool succeeded,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _links.RecordCodeEmailResultAsync(workshopId, linkId, expectedAccessCodeHash, succeeded, now, cancellationToken);

    public Task<bool> FallBackToEmailAsync(
        Guid workshopId,
        Guid linkId,
        string expectedAccessCodeHash,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _links.FallBackToEmailAsync(workshopId, linkId, expectedAccessCodeHash, now, cancellationToken);

    public Task<int> ShortenLinksOnJobDeliveredAsync(
        Guid workshopId,
        Guid jobId,
        DateTimeOffset deliveredAt,
        CancellationToken cancellationToken) =>
        _links.ShortenLinksOnJobDeliveredAsync(workshopId, jobId, deliveredAt, cancellationToken);

    public Task<PublicLinkInspection?> InspectPublicLinkAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _publicDocs.InspectPublicLinkAsync(tokenHash, sessionHash, now, cancellationToken);

    public Task<PublicOpenLinkResult> OpenPublicLinkAsync(
        string tokenHash,
        Func<Guid, string, bool> verifyCode,
        OpaqueToken candidateSession,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verifyCode);
        ArgumentNullException.ThrowIfNull(candidateSession);
        return _publicDocs.OpenPublicLinkAsync(tokenHash, verifyCode, candidateSession, now, cancellationToken);
    }

    public Task<PublicPdfCheckResult> CheckPublicPdfAccessAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _publicDocs.CheckPublicPdfAccessAsync(tokenHash, sessionHash, now, cancellationToken);

    public Task<DocumentCleanupCounts> CleanupExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        _publicDocs.CleanupExpiredAsync(now, cancellationToken);

    public Task<IReadOnlySet<Guid>> FindSavedDocumentIdsAsync(
        Guid workshopId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        return _versions.FindSavedDocumentIdsAsync(workshopId, documentIds, cancellationToken);
    }
}
