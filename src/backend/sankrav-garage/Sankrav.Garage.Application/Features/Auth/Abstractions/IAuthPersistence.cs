using ErrorOr;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Application.Features.Auth.Abstractions;

public sealed record SessionIssueResult(
    StaffUser User,
    StaffSession Session,
    WorkshopSummaryDto? ActiveWorkshop,
    IReadOnlyList<WorkshopSummaryDto> Workshops);

public sealed record RotateSessionPersistenceInput(
    string PresentedRefreshHash,
    Guid? SwitchWorkshopId,
    string SuccessorRefreshHash,
    DateTimeOffset SuccessorRefreshExpiresAt,
    DateTimeOffset Now);

public interface IAuthPersistence
{
    Task<StaffUser?> FindUserByIdAsync(Guid staffUserId, CancellationToken cancellationToken);
    Task<ErrorOr<SessionIssueResult>> RotateSessionAsync(
        RotateSessionPersistenceInput input,
        CancellationToken cancellationToken);
    Task RevokeSessionAsync(
        string? refreshTokenHash,
        Guid? sessionId,
        Guid? staffUserId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<WorkshopSummaryDto>> GetActiveWorkshopsAsync(
        Guid staffUserId,
        CancellationToken cancellationToken);
}
