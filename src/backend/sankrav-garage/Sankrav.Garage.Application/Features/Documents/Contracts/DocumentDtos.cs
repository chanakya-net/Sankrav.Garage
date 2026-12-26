using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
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

/// <summary>
/// A frozen document version. Exactly one of Content (intake receipt), Estimate or Completion is set, matching Kind.
/// </summary>
public sealed record DocumentVersionDto(
    Guid Id,
    Guid JobId,
    DocumentKind Kind,
    int Version,
    int SchemaVersion,
    string Language,
    IntakeReceiptContentV1? Content,
    EstimateContentV1? Estimate,
    CompletionContentV1? Completion,
    int PhotoCount,
    bool PdfReady,
    DateTimeOffset CreatedAt,
    string CreatedByName,
    IReadOnlyList<DocumentLinkDto> Links)
{
    public static DocumentVersionDto From(
        DocumentVersion version,
        FrozenDocumentContent content,
        int photoCount,
        bool pdfReady,
        string createdByName,
        IReadOnlyList<DocumentLinkDto> links)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(content);
        return new DocumentVersionDto(
            version.Id,
            version.JobId,
            version.Kind,
            version.Version,
            version.SchemaVersion,
            version.Language,
            content.Intake,
            content.Estimate,
            content.Completion,
            photoCount,
            pdfReady,
            version.CreatedAt,
            createdByName,
            links);
    }
}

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
    /// <summary>The customer also gets the link by WhatsApp, so staff need not share it.</summary>
    public bool LinkSentByWhatsApp { get; init; }

    public override string ToString() => nameof(CreatedDocumentLinkDto);
}

public sealed record ResendAccessCodeResultDto(
    Guid LinkId,
    string RecipientEmailMasked,
    DocumentCodeEmailStatus CodeEmailStatus);

public sealed record DocumentPdfResult(
    byte[] Bytes,
    string FileName);
