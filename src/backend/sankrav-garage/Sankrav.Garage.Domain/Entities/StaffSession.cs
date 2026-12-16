namespace Sankrav.Garage.Domain.Entities;

public sealed record SessionCreateInput(
    Guid StaffUserId,
    Guid? WorkshopId,
    long SecurityVersion,
    string RefreshHash,
    DateTimeOffset ExpiresAt,
    Guid? FamilyId = null,
    Guid? ParentSessionId = null);

public sealed class StaffSession
{
    private StaffSession()
    {
    }

    public Guid Id { get; private set; }
    public Guid FamilyId { get; private set; }
    public Guid StaffUserId { get; private set; }
    public Guid? WorkshopId { get; private set; }
    public long SecurityVersion { get; private set; }
    public string RefreshHash { get; private set; } = string.Empty;
    public Guid? ParentSessionId { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevocationReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsConsumed => ConsumedAt is not null;
    public bool IsRevoked => RevokedAt is not null;

    public bool IsUsable(DateTimeOffset now) =>
        ConsumedAt is null && RevokedAt is null && ExpiresAt > now;

    public static StaffSession Create(SessionCreateInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = Guid.NewGuid();
        return new StaffSession
        {
            Id = id,
            FamilyId = input.FamilyId ?? id,
            StaffUserId = input.StaffUserId,
            WorkshopId = input.WorkshopId,
            SecurityVersion = input.SecurityVersion,
            RefreshHash = input.RefreshHash,
            ParentSessionId = input.ParentSessionId,
            ExpiresAt = input.ExpiresAt,
            CreatedAt = now,
        };
    }

    public StaffSession Rotate(
        Guid? workshopId,
        long securityVersion,
        string successorRefreshHash,
        DateTimeOffset successorExpiresAt,
        DateTimeOffset now)
    {
        ConsumedAt = now;
        var nextFamily = workshopId == WorkshopId ? FamilyId : Guid.NewGuid();
        return Create(
            new SessionCreateInput(
                StaffUserId,
                workshopId,
                securityVersion,
                successorRefreshHash,
                successorExpiresAt,
                nextFamily,
                Id),
            now);
    }

    public void Revoke(string reason, DateTimeOffset now)
    {
        if (RevokedAt is not null)
        {
            return;
        }

        RevokedAt = now;
        RevocationReason = reason;
    }
}
