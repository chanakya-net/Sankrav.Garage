using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Workshops.Contracts;

public sealed record WorkshopDto(
    Guid Id,
    string Name,
    string Phone,
    string Address,
    string TimeZone,
    string DocumentLanguage,
    DateTimeOffset CreatedAt,
    int JobAgeingDays);

public sealed record CreateWorkshopResponse(
    WorkshopDto Workshop,
    AuthSessionResponse Session);

public sealed record WorkshopMemberDto(
    Guid MemberId,
    Guid StaffUserId,
    string DisplayName,
    string? Email,
    string? Phone,
    WorkshopRole Role,
    MembershipStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RemovedAt);

public sealed record StaffInvitationDto(
    Guid Id,
    Guid WorkshopId,
    string Email,
    WorkshopRole Role,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset CreatedAt);
