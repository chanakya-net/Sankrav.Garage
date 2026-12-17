namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// A 30-minute viewing session bound to one share link. Never extended.
/// </summary>
public sealed class DocumentViewSession
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private DocumentViewSession()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid LinkId { get; private set; }
    public string SessionHash { get; private set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static DocumentViewSession Create(Guid workshopId, Guid linkId, string sessionHash, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionHash);
        return new DocumentViewSession
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            LinkId = linkId,
            SessionHash = sessionHash,
            ExpiresAt = now.Add(Lifetime),
            CreatedAt = now,
        };
    }

    public bool IsActive(DateTimeOffset now) => now < ExpiresAt;
}
