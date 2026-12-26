using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Entities;

public sealed record DocumentVersionCreateInput(
    Guid Id,
    Guid WorkshopId,
    Guid JobId,
    DocumentKind Kind,
    int Version,
    int SchemaVersion,
    string ContentJson,
    string ContentHash,
    string Language,
    Guid CreatedBy,
    DateTimeOffset CreatedAt);

/// <summary>
/// A frozen customer document version. Once inserted, neither the app nor the runtime database role
/// may update or delete it.
/// </summary>
public sealed class DocumentVersion
{
    private DocumentVersion()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public DocumentKind Kind { get; private set; }

    /// <summary>
    /// An intake receipt uses the same six digits by WhatsApp and by email. Other documents keep the longer code.
    /// </summary>
    public bool HasShortAccessCode => Kind == DocumentKind.Intake;

    public int Version { get; private set; }
    public int SchemaVersion { get; private set; }
    public string ContentJson { get; private set; } = string.Empty;
    public string ContentHash { get; private set; } = string.Empty;
    public string Language { get; private set; } = string.Empty;
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static DocumentVersion Create(DocumentVersionCreateInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new DocumentVersion
        {
            Id = input.Id,
            WorkshopId = input.WorkshopId,
            JobId = input.JobId,
            Kind = input.Kind,
            Version = input.Version,
            SchemaVersion = input.SchemaVersion,
            ContentJson = input.ContentJson,
            ContentHash = input.ContentHash,
            Language = input.Language,
            CreatedBy = input.CreatedBy,
            CreatedAt = input.CreatedAt,
        };
    }
}

public sealed record DocumentPhotoCreateInput(
    Guid WorkshopId,
    Guid DocumentId,
    Guid SourcePhotoId,
    int SortOrder,
    string BlobPath,
    string ContentHash,
    int Bytes);

/// <summary>
/// A frozen copy of a chosen job photo included in a document version.
/// Deleting or purging the source job photo later leaves this record and its copied file untouched.
/// </summary>
public sealed class DocumentPhoto
{
    public const int BlobPathMaxLength = 256;

    private DocumentPhoto()
    {
    }

    public Guid WorkshopId { get; private set; }
    public Guid DocumentId { get; private set; }
    public Guid SourcePhotoId { get; private set; }
    public int SortOrder { get; private set; }
    public string BlobPath { get; private set; } = string.Empty;
    public string ContentHash { get; private set; } = string.Empty;
    public int Bytes { get; private set; }

    public static DocumentPhoto Create(DocumentPhotoCreateInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new DocumentPhoto
        {
            WorkshopId = input.WorkshopId,
            DocumentId = input.DocumentId,
            SourcePhotoId = input.SourcePhotoId,
            SortOrder = input.SortOrder,
            BlobPath = input.BlobPath,
            ContentHash = input.ContentHash,
            Bytes = input.Bytes,
        };
    }
}
