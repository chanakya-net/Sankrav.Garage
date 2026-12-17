using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Abstractions.Documents;

public sealed record DocumentPhotoAsset(
    Guid SourcePhotoId,
    PhotoKind Kind,
    DateTimeOffset TakenAt,
    byte[] Bytes);

public sealed record DocumentPhotoLink(
    Guid SourcePhotoId,
    PhotoKind Kind,
    DateTimeOffset TakenAt,
    Uri Url);

public sealed record DocumentRenderModel(
    Guid DocumentId,
    DocumentKind Kind,
    int Version,
    int SchemaVersion,
    string Language,
    DateTimeOffset CreatedAt,
    FrozenDocumentContent Content);

public interface IDocumentRenderer
{
    byte[] RenderPdf(DocumentRenderModel model, IReadOnlyList<DocumentPhotoAsset> photos);

    string RenderPublicCodePromptHtml(string rawToken, string maskedEmail, string language, string? errorMessage = null);

    string RenderPublicDocumentHtml(
        string rawToken,
        DocumentRenderModel model,
        IReadOnlyList<DocumentPhotoLink> photos,
        bool pdfReady);

    string RenderPublicUnavailableHtml(string language);

    string RenderPublicPdfNotReadyHtml(string rawToken, string language);
}
