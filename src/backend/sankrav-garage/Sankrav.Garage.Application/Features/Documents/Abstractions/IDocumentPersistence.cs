using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Documents.Abstractions;

public sealed record DocumentSnapshotSource(
    Workshop Workshop,
    Job Job,
    JobIntake Intake,
    IReadOnlyList<JobPhoto> ChosenPhotos);

public sealed record CreateDocumentVersionInput(
    WorkshopScope Scope,
    Guid JobId,
    DocumentKind Kind,
    int ExpectedRevision,
    Guid RequestKey,
    string RequestFingerprint,
    Guid CandidateDocumentId,
    string Language,
    IReadOnlyList<Guid> PhotoIds,
    IReadOnlyList<DocumentPhoto> CopiedPhotos,
    DateTimeOffset Now);

public sealed record CreatedDocumentVersionRecord(
    DocumentVersion Version,
    IntakeReceiptContentV1 Content,
    IReadOnlyList<DocumentPhoto> Photos,
    string CreatedByName,
    bool Replayed);

public sealed record LoadedDocumentForPdf(
    DocumentVersion Version,
    IntakeReceiptContentV1 Content,
    IReadOnlyList<DocumentPhoto> Photos);

public sealed record CreateDocumentLinkPersistenceInput(
    WorkshopScope Scope,
    Guid DocumentId,
    Guid LinkId,
    string TokenHash,
    string RecipientEmail,
    string AccessCodeHash,
    int ExpiresInDays,
    int? DeleteAfterDeliveryDays,
    DateTimeOffset Now,
    bool SaveEmailToCustomer = true);

public sealed record CreatedDocumentLinkRecord(
    DocumentLink Link,
    string WorkshopName,
    string WorkshopTimeZone,
    string DocumentLanguage,
    string RecipientEmail);

public sealed record ResentAccessCodeRecord(
    DocumentLink Link,
    string WorkshopName,
    string WorkshopTimeZone,
    string DocumentLanguage,
    string RecipientEmail);

public sealed record PublicLinkInspection(
    Guid WorkshopId,
    Guid LinkId,
    Guid DocumentId,
    string RecipientEmailMasked,
    string DocumentLanguage,
    bool HasValidSession,
    DocumentVersion? Version,
    IntakeReceiptContentV1? Content,
    IReadOnlyList<DocumentPhoto>? Photos);

public enum PublicOpenOutcomeKind
{
    Opened = 1,
    Unavailable = 2,
    WrongCode = 3,
    LockedHourly = 4,
    LockedUntilResend = 5,
}

public sealed record PublicOpenLinkResult(
    PublicOpenOutcomeKind Outcome,
    string Language,
    string? RecipientEmailMasked = null,
    string? SessionTokenPlaintext = null,
    DateTimeOffset? SessionExpiresAt = null,
    DocumentVersion? Version = null,
    IntakeReceiptContentV1? Content = null,
    IReadOnlyList<DocumentPhoto>? Photos = null)
{
    public override string ToString() => nameof(PublicOpenLinkResult);
}

public sealed record PublicPdfCheckResult(
    bool LinkAvailable,
    bool SessionValid,
    string Language,
    string? RecipientEmailMasked = null,
    LoadedDocumentForPdf? Document = null);

public sealed record DocumentCleanupCounts(int LinksEnded, int SessionsDeleted, int StaleQueuedEmailsFailed = 0);

public interface IDocumentPersistence
{
    Task<WorkshopDocumentSettingsDto> GetSettingsAsync(Guid workshopId, CancellationToken cancellationToken);

    Task<ErrorOr<WorkshopDocumentSettingsDto>> UpdateSettingsAsync(
        Guid workshopId,
        int linkDefaultDays,
        bool deleteAfterDeliveryDefault,
        int deleteAfterDeliveryDays,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<DocumentSnapshotSource>> LoadSnapshotSourceAsync(
        WorkshopScope scope,
        Guid jobId,
        IReadOnlyList<Guid> photoIds,
        CancellationToken cancellationToken);

    Task<ErrorOr<DocumentVersionDto?>> CheckExistingRequestKeyAsync(
        WorkshopScope scope,
        Guid requestKey,
        string requestFingerprint,
        CancellationToken cancellationToken);

    Task<ErrorOr<CreatedDocumentVersionRecord>> CreateVersionAsync(
        CreateDocumentVersionInput input,
        CancellationToken cancellationToken);

    Task<ErrorOr<JobDocumentsDto>> ListJobDocumentsAsync(
        WorkshopScope scope,
        Guid jobId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<LoadedDocumentForPdf>> LoadDocumentForPdfAsync(
        WorkshopScope scope,
        Guid documentId,
        CancellationToken cancellationToken);

    Task<LoadedDocumentForPdf?> LoadDocumentForBackgroundPdfAsync(
        Guid workshopId,
        Guid documentId,
        CancellationToken cancellationToken);

    Task<ErrorOr<CreatedDocumentLinkRecord>> CreateLinkAsync(
        CreateDocumentLinkPersistenceInput input,
        CancellationToken cancellationToken);

    Task<ErrorOr<Success>> RecordLinkSharedAsync(
        WorkshopScope scope,
        Guid linkId,
        string channel,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<ResentAccessCodeRecord>> ResendAccessCodeAsync(
        WorkshopScope scope,
        Guid linkId,
        string newAccessCodeHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<Success>> RevokeLinkAsync(
        WorkshopScope scope,
        Guid linkId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task RecordCodeEmailResultAsync(
        Guid workshopId,
        Guid linkId,
        string expectedAccessCodeHash,
        bool succeeded,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<int> ShortenLinksOnJobDeliveredAsync(
        Guid workshopId,
        Guid jobId,
        DateTimeOffset deliveredAt,
        CancellationToken cancellationToken);

    Task<PublicLinkInspection?> InspectPublicLinkAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<PublicOpenLinkResult> OpenPublicLinkAsync(
        string tokenHash,
        Func<Guid, string, bool> verifyCode,
        OpaqueToken candidateSession,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<PublicPdfCheckResult> CheckPublicPdfAccessAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<DocumentCleanupCounts> CleanupExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> FindSavedDocumentIdsAsync(
        Guid workshopId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken);
}
