using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Persistence;

public sealed class LiveSessionAuthority(
    GarageDbContext dbContext,
    TimeProvider timeProvider) : ILiveSessionAuthority
{
    public async Task<LiveSessionAuthorityResult> ValidateAsync(
        SessionClaims claims,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var now = timeProvider.GetUtcNow();

        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.StaffUserIdSetting, claims.StaffUserId.ToString("D")),
                (PostgresSessionSettings.WorkshopIdSetting, claims.WorkshopId?.ToString("D") ?? string.Empty),
            ],
            cancellationToken);

        var result = claims.WorkshopId is { } workshopId && claims.WorkshopRole is { } workshopRole
            ? await ValidateScopedAsync(claims, workshopId, workshopRole, now, cancellationToken)
            : claims.WorkshopId is null && claims.WorkshopRole is null
                ? await ValidateUnscopedAsync(claims, now, cancellationToken)
                : new LiveSessionAuthorityResult(false);

        await tx.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<LiveSessionAuthorityResult> ValidateScopedAsync(
        SessionClaims claims,
        Guid workshopId,
        WorkshopRole workshopRole,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var matched = await (
            from session in dbContext.StaffSessions.AsNoTracking()
            join user in dbContext.StaffUsers.AsNoTracking() on session.StaffUserId equals user.Id
            join member in dbContext.WorkshopMembers.AsNoTracking()
                on new { session.StaffUserId, WorkshopId = workshopId }
                equals new { member.StaffUserId, member.WorkshopId }
            where session.Id == claims.SessionId
                && session.StaffUserId == claims.StaffUserId
                && session.WorkshopId == workshopId
                && session.SecurityVersion == claims.SecurityVersion
                && session.RevokedAt == null
                && session.ConsumedAt == null
                && session.ExpiresAt > now
                && user.SecurityVersion == claims.SecurityVersion
                && user.IsActive
                && user.EmailVerified
                && member.Status == MembershipStatus.Active
                && member.Role == workshopRole
            select new { member.Id, member.Role })
            .SingleOrDefaultAsync(cancellationToken);

        return matched is null
            ? new LiveSessionAuthorityResult(false)
            : new LiveSessionAuthorityResult(true, matched.Id, matched.Role);
    }

    private async Task<LiveSessionAuthorityResult> ValidateUnscopedAsync(
        SessionClaims claims,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var isValid = await (
            from session in dbContext.StaffSessions.AsNoTracking()
            join user in dbContext.StaffUsers.AsNoTracking() on session.StaffUserId equals user.Id
            where session.Id == claims.SessionId
                && session.StaffUserId == claims.StaffUserId
                && session.WorkshopId == null
                && session.SecurityVersion == claims.SecurityVersion
                && session.RevokedAt == null
                && session.ConsumedAt == null
                && session.ExpiresAt > now
                && user.SecurityVersion == claims.SecurityVersion
                && user.IsActive
                && user.EmailVerified
            select session.Id)
            .AnyAsync(cancellationToken);

        return new LiveSessionAuthorityResult(isValid);
    }
}
