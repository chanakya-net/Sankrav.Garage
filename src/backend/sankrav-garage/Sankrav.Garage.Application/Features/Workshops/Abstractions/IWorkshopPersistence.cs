using ErrorOr;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Workshops.Abstractions;

public sealed record CreateWorkshopPersistenceInput(
    Guid CreatorStaffUserId,
    Workshop Workshop,
    string RefreshTokenHash,
    DateTimeOffset RefreshExpiresAt,
    DateTimeOffset Now);

public sealed record CreateWorkshopPersistenceResult(
    Workshop Workshop,
    SessionIssueResult Session);

public sealed record CreateInvitationPersistenceInput(
    Guid WorkshopId,
    Guid CallerStaffUserId,
    string TargetEmail,
    WorkshopRole Role,
    string TokenHash,
    DateTimeOffset ExpiresAt,
    DateTimeOffset Now);

public sealed record CreatedInvitationResult(
    StaffInvitation Invitation,
    string WorkshopName,
    string InvitedByName);

public sealed record AcceptInvitationPersistenceInput(
    string TokenHash,
    Guid? AuthenticatedStaffUserId,
    string? DisplayName,
    string? PasswordHash,
    string RefreshTokenHash,
    DateTimeOffset RefreshExpiresAt,
    DateTimeOffset Now);

public interface IWorkshopPersistence
{
    Task<ErrorOr<CreateWorkshopPersistenceResult>> CreateWorkshopWithOwnerAsync(
        CreateWorkshopPersistenceInput input,
        CancellationToken cancellationToken);

    Task<Workshop?> GetWorkshopAsync(Guid workshopId, CancellationToken cancellationToken);

    Task<ErrorOr<Workshop>> UpdateWorkshopAsync(
        Guid workshopId,
        WorkshopProfileInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkshopMemberDto>> ListMembersAsync(
        Guid workshopId,
        CancellationToken cancellationToken);

    Task<ErrorOr<WorkshopMemberDto>> ChangeMemberRoleAsync(
        Guid workshopId,
        Guid callerStaffUserId,
        Guid memberId,
        WorkshopRole newRole,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<Success>> RemoveMemberAsync(
        Guid workshopId,
        Guid callerStaffUserId,
        Guid memberId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<CreatedInvitationResult>> CreateInvitationAsync(
        CreateInvitationPersistenceInput input,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<StaffInvitationDto>> ListInvitationsAsync(
        Guid workshopId,
        CancellationToken cancellationToken);

    Task<ErrorOr<SessionIssueResult>> AcceptInvitationAsync(
        AcceptInvitationPersistenceInput input,
        CancellationToken cancellationToken);
}
