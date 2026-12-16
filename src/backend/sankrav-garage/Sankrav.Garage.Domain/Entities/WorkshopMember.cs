using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

public sealed class WorkshopMember
{
    private WorkshopMember()
    {
    }

    /// <summary>
    /// Stable staff ID shared with downstream integrations. Never changes and is never reused.
    /// </summary>
    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid StaffUserId { get; private set; }
    public WorkshopRole Role { get; private set; }
    public MembershipStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? RemovedAt { get; private set; }

    public bool IsActive => Status == MembershipStatus.Active;

    public static WorkshopMember Create(
        Guid workshopId,
        Guid staffUserId,
        WorkshopRole role,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            StaffUserId = staffUserId,
            Role = role,
            Status = MembershipStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };

    public ErrorOr<Success> ChangeRole(WorkshopRole newRole, DateTimeOffset now)
    {
        if (Status != MembershipStatus.Active)
        {
            return GarageErrors.Member.AlreadyRemoved;
        }

        Role = newRole;
        UpdatedAt = now;
        return Result.Success;
    }

    public ErrorOr<Success> Remove(DateTimeOffset now)
    {
        if (Status == MembershipStatus.Removed)
        {
            return GarageErrors.Member.AlreadyRemoved;
        }

        Status = MembershipStatus.Removed;
        RemovedAt = now;
        UpdatedAt = now;
        return Result.Success;
    }
}
