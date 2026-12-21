using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

public sealed record InvitationCreateInput(
    Guid WorkshopId,
    Guid InvitedByMemberId,
    string Email,
    WorkshopRole Role,
    DateTimeOffset ExpiresAt);

public sealed class StaffInvitation
{
    private StaffInvitation()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid InvitedByMemberId { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string EmailNormalized { get; private set; } = string.Empty;
    public WorkshopRole Role { get; private set; }
    public long Version { get; private set; } = 1;
    public Guid? ChallengeId { get; private set; }
    public string MaskedEmail { get; private set; } = string.Empty;
    public string DeliveryState { get; private set; } = "queued";
    public DateTimeOffset? NextAttempt { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public Guid? AcceptedByUserId { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static StaffInvitation Create(InvitationCreateInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var trimmed = input.Email.Trim();
        return new StaffInvitation
        {
            Id = Guid.NewGuid(),
            WorkshopId = input.WorkshopId,
            InvitedByMemberId = input.InvitedByMemberId,
            Email = trimmed,
            EmailNormalized = StaffUser.NormalizeEmail(trimmed),
            Role = input.Role,
            MaskedEmail = "***@" + trimmed.Split('@')[^1],
            NextAttempt = now,
            ExpiresAt = input.ExpiresAt,
            CreatedAt = now,
        };
    }

    public bool IsPending(DateTimeOffset now) =>
        AcceptedAt is null && RevokedAt is null && ExpiresAt > now;

    public ErrorOr<Success> Accept(Guid staffUserId, DateTimeOffset now)
    {
        if (!IsPending(now))
        {
            return GarageErrors.Invitation.InvalidOrExpired;
        }

        AcceptedAt = now;
        NextAttempt = null;
        AcceptedByUserId = staffUserId;
        return Result.Success;
    }

    public void Revoke(DateTimeOffset now)
    {
        if (RevokedAt is null && AcceptedAt is null)
        {
            RevokedAt = now;
            NextAttempt = now;
            Attempts = 0;
        }
    }
}
