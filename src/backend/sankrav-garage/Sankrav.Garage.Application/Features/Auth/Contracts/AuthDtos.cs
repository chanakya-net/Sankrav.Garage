using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Auth.Contracts;

public sealed record StaffUserDto(
    Guid Id,
    string DisplayName,
    string? Email,
    string? Phone,
    bool EmailVerified);

public sealed record WorkshopSummaryDto(
    Guid WorkshopId,
    string Name,
    WorkshopRole Role,
    Guid MemberId,
    string? TimeZone = null);

public sealed record AuthSessionResponse(
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    DateTimeOffset RefreshTokenExpiresAt,
    Guid SessionId,
    StaffUserDto User,
    WorkshopSummaryDto? ActiveWorkshop,
    IReadOnlyList<WorkshopSummaryDto> Workshops,
    string? SignOutToken = null,
    Guid FamilyId = default,
    bool OwnerVerified = false)
{
    public override string ToString() => nameof(AuthSessionResponse);
}

public sealed record CurrentStaffResponse(
    StaffUserDto User,
    WorkshopSummaryDto? ActiveWorkshop,
    IReadOnlyList<WorkshopSummaryDto> Workshops,
    string AccountStatus = "active");
