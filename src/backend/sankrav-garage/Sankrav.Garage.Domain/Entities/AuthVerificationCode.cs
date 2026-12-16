using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Entities;

public sealed record PendingRegistrationProfile(string? DisplayName, string? Phone = null);

public sealed class AuthVerificationCode
{
    public const int MaxAttempts = 5;

    private AuthVerificationCode()
    {
    }

    public Guid Id { get; private set; }
    public Guid StaffUserId { get; private set; }
    public VerificationPurpose Purpose { get; private set; }
    public string CodeHash { get; private set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }
    public int AttemptCount { get; private set; }
    public string? PendingDisplayName { get; private set; }
    public string? PendingPhone { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static AuthVerificationCode Create(
        Guid staffUserId,
        VerificationPurpose purpose,
        string codeHash,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        PendingRegistrationProfile? pendingProfile = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            StaffUserId = staffUserId,
            Purpose = purpose,
            CodeHash = codeHash,
            ExpiresAt = expiresAt,
            AttemptCount = 0,
            PendingDisplayName = string.IsNullOrWhiteSpace(pendingProfile?.DisplayName)
                ? null
                : pendingProfile.DisplayName.Trim(),
            PendingPhone = string.IsNullOrWhiteSpace(pendingProfile?.Phone)
                ? null
                : pendingProfile.Phone.Trim(),
            CreatedAt = now,
        };

    public bool IsUsable(DateTimeOffset now) =>
        ConsumedAt is null && AttemptCount < MaxAttempts && ExpiresAt > now;

    public void RecordFailedAttempt() => AttemptCount++;

    public void Consume(DateTimeOffset now) => ConsumedAt = now;
}
