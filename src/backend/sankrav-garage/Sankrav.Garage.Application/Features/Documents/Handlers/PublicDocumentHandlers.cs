using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Application.Features.Documents.Handlers;

public sealed record PublicHtmlResponse(
    int StatusCode,
    string Html,
    string? NewSessionToken = null,
    DateTimeOffset? NewSessionExpiresAt = null,
    bool ClearSessionCookie = false,
    IReadOnlyList<string>? AllowedImageOrigins = null)
{
    public override string ToString() => nameof(PublicHtmlResponse);
}

public sealed record PublicPdfResponse(
    int StatusCode,
    byte[]? PdfBytes = null,
    string? FileName = null,
    string? FallbackHtml = null,
    bool ClearSessionCookie = false);

public sealed record GetPublicDocumentPageQuery(string Token, string? SessionToken);

public sealed class GetPublicDocumentPageQueryHandler(
    IDocumentPersistence persistence,
    IOpaqueTokenPrimitives tokenPrimitives,
    IDocumentBlobStore blobStore,
    IDocumentRenderer renderer,
    TimeProvider timeProvider)
{
    public async Task<PublicHtmlResponse> Handle(GetPublicDocumentPageQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var token = NormalizeToken(query.Token);
        var tokenHash = tokenPrimitives.HashToken(token);
        var sessionHash = string.IsNullOrWhiteSpace(query.SessionToken)
            ? null
            : tokenPrimitives.HashToken(query.SessionToken.Trim());

        var inspection = await persistence.InspectPublicLinkAsync(tokenHash, sessionHash, timeProvider.GetUtcNow(), cancellationToken);
        if (inspection is null)
        {
            return new PublicHtmlResponse(
                404,
                renderer.RenderPublicUnavailableHtml(DocumentLanguages.Default),
                ClearSessionCookie: !string.IsNullOrEmpty(sessionHash));
        }

        if (inspection.HasValidSession && inspection.Version is not null && inspection.Content is not null)
        {
            var pageInput = new PublicDocumentPageInput(
                token,
                inspection.Version,
                inspection.Content,
                inspection.Photos ?? []);
            return await BuildDocumentPageAsync(pageInput, blobStore, renderer, cancellationToken);
        }

        var prompt = renderer.RenderPublicCodePromptHtml(token, inspection.RecipientEmailMasked, inspection.DocumentLanguage);
        return new PublicHtmlResponse(200, prompt, ClearSessionCookie: !string.IsNullOrEmpty(sessionHash));
    }

    internal static string NormalizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 128)
        {
            return "__invalid__";
        }

        return raw.Trim();
    }

    internal sealed record PublicDocumentPageInput(
        string RawToken,
        DocumentVersion Version,
        IntakeReceiptContentV1 Content,
        IReadOnlyList<DocumentPhoto> StoredPhotos,
        string? NewSessionToken = null,
        DateTimeOffset? NewSessionExpiresAt = null);

    internal static async Task<PublicHtmlResponse> BuildDocumentPageAsync(
        PublicDocumentPageInput input,
        IDocumentBlobStore blobStore,
        IDocumentRenderer renderer,
        CancellationToken cancellationToken)
    {
        var snapshotsById = input.Content.Photos.ToDictionary(p => p.SourcePhotoId);
        var photoLinks = new List<DocumentPhotoLink>(input.StoredPhotos.Count);
        var imageOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var photo in input.StoredPhotos.OrderBy(p => p.SortOrder))
        {
            if (!snapshotsById.TryGetValue(photo.SourcePhotoId, out var snapshot))
            {
                continue;
            }

            try
            {
                var uri = await blobStore.CreateReadLinkAsync(photo.BlobPath, blobStore.ReadLinkLifetime, cancellationToken);
                photoLinks.Add(new DocumentPhotoLink(snapshot.SourcePhotoId, snapshot.Kind, snapshot.TakenAt, uri));
                imageOrigins.Add(uri.GetLeftPart(UriPartial.Authority));
            }
            catch (PhotoStorageUnavailableException)
            {
                // Leave out a photo link only when storage is temporarily unreachable.
            }
        }

        var model = new DocumentRenderModel(
            input.Version.Id,
            input.Version.Kind,
            input.Version.Version,
            input.Version.SchemaVersion,
            input.Version.Language,
            input.Version.CreatedAt,
            input.Content);
        var html = renderer.RenderPublicDocumentHtml(input.RawToken, model, photoLinks, pdfReady: true);
        return new PublicHtmlResponse(
            200,
            html,
            input.NewSessionToken,
            input.NewSessionExpiresAt,
            AllowedImageOrigins: imageOrigins.ToArray());
    }
}

public sealed record OpenPublicDocumentCommand(string Token, string Code)
{
    public override string ToString() => nameof(OpenPublicDocumentCommand);
}

public sealed class OpenPublicDocumentCommandHandler(
    IDocumentPersistence persistence,
    IOpaqueTokenPrimitives tokenPrimitives,
    IDocumentAccessCodePrimitives codePrimitives,
    IDocumentBlobStore blobStore,
    IDocumentRenderer renderer,
    TimeProvider timeProvider)
{
    private const int SessionTokenBytes = 32;

    public async Task<PublicHtmlResponse> Handle(OpenPublicDocumentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var token = GetPublicDocumentPageQueryHandler.NormalizeToken(command.Token);
        var tokenHash = tokenPrimitives.HashToken(token);
        var candidateSession = tokenPrimitives.CreateToken(SessionTokenBytes);
        var result = await persistence.OpenPublicLinkAsync(
            tokenHash,
            (linkId, storedHash) => codePrimitives.VerifyAccessCode(linkId, storedHash, command.Code),
            candidateSession,
            timeProvider.GetUtcNow(),
            cancellationToken);

        return result.Outcome switch
        {
            PublicOpenOutcomeKind.Unavailable => new PublicHtmlResponse(
                404,
                renderer.RenderPublicUnavailableHtml(DocumentLanguages.Default),
                ClearSessionCookie: true),
            PublicOpenOutcomeKind.WrongCode => new PublicHtmlResponse(
                401,
                renderer.RenderPublicCodePromptHtml(
                    token,
                    result.RecipientEmailMasked ?? string.Empty,
                    result.Language,
                    "wrong")),
            PublicOpenOutcomeKind.LockedHourly => new PublicHtmlResponse(
                429,
                renderer.RenderPublicCodePromptHtml(
                    token,
                    result.RecipientEmailMasked ?? string.Empty,
                    result.Language,
                    "locked_hourly")),
            PublicOpenOutcomeKind.LockedUntilResend => new PublicHtmlResponse(
                429,
                renderer.RenderPublicCodePromptHtml(
                    token,
                    result.RecipientEmailMasked ?? string.Empty,
                    result.Language,
                    "locked_resend")),
            PublicOpenOutcomeKind.Opened => await GetPublicDocumentPageQueryHandler.BuildDocumentPageAsync(
                new GetPublicDocumentPageQueryHandler.PublicDocumentPageInput(
                    token,
                    result.Version!,
                    result.Content!,
                    result.Photos ?? [],
                    result.SessionTokenPlaintext,
                    result.SessionExpiresAt),
                blobStore,
                renderer,
                cancellationToken),
            _ => new PublicHtmlResponse(404, renderer.RenderPublicUnavailableHtml(DocumentLanguages.Default)),
        };
    }
}

public sealed record GetPublicDocumentPdfQuery(string Token, string? SessionToken);

public sealed partial class GetPublicDocumentPdfQueryHandler(
    IDocumentPersistence persistence,
    IOpaqueTokenPrimitives tokenPrimitives,
    IDocumentBlobStore blobStore,
    IDocumentRenderer renderer,
    TimeProvider timeProvider,
    ILogger<GetPublicDocumentPdfQueryHandler> logger)
{
    public async Task<PublicPdfResponse> Handle(GetPublicDocumentPdfQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var token = GetPublicDocumentPageQueryHandler.NormalizeToken(query.Token);
        var tokenHash = tokenPrimitives.HashToken(token);
        var sessionHash = string.IsNullOrWhiteSpace(query.SessionToken)
            ? null
            : tokenPrimitives.HashToken(query.SessionToken.Trim());

        var check = await persistence.CheckPublicPdfAccessAsync(tokenHash, sessionHash, timeProvider.GetUtcNow(), cancellationToken);
        if (!check.LinkAvailable)
        {
            return new PublicPdfResponse(
                404,
                FallbackHtml: renderer.RenderPublicUnavailableHtml(DocumentLanguages.Default),
                ClearSessionCookie: !string.IsNullOrEmpty(sessionHash));
        }

        if (!check.SessionValid || check.Document is null)
        {
            return new PublicPdfResponse(
                401,
                FallbackHtml: renderer.RenderPublicCodePromptHtml(token, check.RecipientEmailMasked ?? string.Empty, check.Language),
                ClearSessionCookie: !string.IsNullOrEmpty(sessionHash));
        }

        var doc = check.Document;
        var fileName = DocumentPdfHelper.BuildFileName(doc.Version, doc.Content);
        var key = DocumentBlobKeys.Pdf(doc.Version.WorkshopId, doc.Version.JobId, doc.Version.Id);
        try
        {
            var stored = await blobStore.TryDownloadBytesAsync(key, cancellationToken);
            if (stored is not null)
            {
                return new PublicPdfResponse(200, stored, fileName);
            }

            var rendered = await DocumentPdfHelper.RenderAndStoreAsync(doc, blobStore, renderer, null, cancellationToken);
            return new PublicPdfResponse(200, rendered, fileName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPublicPdfUnavailable(logger, ex.GetType().Name);
            return new PublicPdfResponse(503, FallbackHtml: renderer.RenderPublicPdfNotReadyHtml(token, check.Language));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public document PDF unavailable due to {FailureType}.")]
    private static partial void LogPublicPdfUnavailable(ILogger logger, string failureType);
}
