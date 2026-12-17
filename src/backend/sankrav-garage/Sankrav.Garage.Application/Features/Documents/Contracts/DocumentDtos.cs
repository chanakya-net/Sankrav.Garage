using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Documents.Contracts;

public sealed record WorkshopDocumentSettingsDto(
    int LinkDefaultDays,
    bool DeleteAfterDeliveryDefault,
    int DeleteAfterDeliveryDays);

public sealed record DocumentPreviewPhotoDto(
    Guid SourcePhotoId,
    PhotoKind Kind,
    DateTimeOffset TakenAt,
    int Width,
    int Height,
    Uri Url);

public sealed record DocumentPreviewDto(
    DocumentKind Kind,
    int JobRevision,
    int SchemaVersion,
    string Language,
    IntakeReceiptContentV1 Content,
    IReadOnlyList<DocumentPreviewPhotoDto> Photos);

public sealed record DocumentLinkDto(
    Guid Id,
    Guid DocumentId,
    string RecipientEmailMasked,
    DocumentCodeEmailStatus CodeEmailStatus,
    DateTimeOffset? CodeSentAt,
    bool IsLocked,
    bool LockedUntilResend,
    DateTimeOffset? LockedUntil,
    DateTimeOffset ExpiresAt,
    int? DeleteAfterDeliveryDays,
    DateTimeOffset EndsAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? EndedAt,
    DocumentLinkEndReason? EndReason,
    DateTimeOffset CreatedAt,
    string CreatedByName);

public sealed record DocumentVersionDto(
    Guid Id,
    Guid JobId,
    DocumentKind Kind,
    int Version,
    int SchemaVersion,
    string Language,
    IntakeReceiptContentV1 Content,
    int PhotoCount,
    bool PdfReady,
    DateTimeOffset CreatedAt,
    string CreatedByName,
    IReadOnlyList<DocumentLinkDto> Links);

public sealed record JobDocumentsDto(
    Guid JobId,
    string DefaultLanguage,
    WorkshopDocumentSettingsDto LinkDefaults,
    IReadOnlyList<DocumentVersionDto> Versions);

public sealed record CreateDocumentResult(DocumentVersionDto Document, bool Replayed);

public sealed record CreatedDocumentLinkDto(
    Guid Id,
    Guid DocumentId,
    string Url,
    string RecipientEmailMasked,
    DocumentCodeEmailStatus CodeEmailStatus,
    DateTimeOffset ExpiresAt,
    int? DeleteAfterDeliveryDays,
    DateTimeOffset EndsAt,
    DateTimeOffset CreatedAt)
{
    public override string ToString() => nameof(CreatedDocumentLinkDto);
}

public sealed record ResendAccessCodeResultDto(
    Guid LinkId,
    string RecipientEmailMasked,
    DocumentCodeEmailStatus CodeEmailStatus);

public sealed record DocumentPdfResult(
    byte[] Bytes,
    string FileName);
