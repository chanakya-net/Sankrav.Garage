using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

public sealed partial class AuthPersistence
{
    public async Task<ErrorOr<SessionIssueResult>> CreateSignInSessionAsync(
        SignInPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.StaffUserIdSetting, input.StaffUserId.ToString("D")),
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
            ],
            cancellationToken);

        var user = await dbContext.StaffUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == input.StaffUserId, cancellationToken);

        if (user is null || !user.IsActive || !user.EmailVerified)
        {
            return GarageErrors.Auth.InvalidCredentials;
        }

        var workshops = await QueryActiveWorkshopsAsync(user.Id, cancellationToken);
        var active = ResolveActiveWorkshop(workshops, input.PreferredWorkshopId);
        if (input.PreferredWorkshopId.HasValue && active is null)
        {
            return GarageErrors.Auth.Forbidden;
        }

        var session = await CreateScopedSessionAsync(
            user,
            active,
            input.RefreshTokenHash,
            input.RefreshExpiresAt,
            input.Now,
            cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return new SessionIssueResult(user, session, active, workshops);
    }

    public async Task<ErrorOr<SessionIssueResult>> RotateSessionAsync(
        RotateSessionPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.SessionRefreshHashSetting, input.PresentedRefreshHash),
            ],
            cancellationToken);

        var session = await dbContext.StaffSessions
            .Where(s => s.RefreshHash == input.PresentedRefreshHash)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (session is null)
        {
            return GarageErrors.Auth.InvalidRefreshToken;
        }

        if (session.IsConsumed)
        {
            await RevokeFamilyForReuseAsync(session.FamilyId, input.Now);
            await tx.CommitAsync(CancellationToken.None);
            return GarageErrors.Auth.InvalidRefreshToken;
        }

        if (!session.IsUsable(input.Now))
        {
            return GarageErrors.Auth.InvalidRefreshToken;
        }

        return await CompleteRotationAsync(session, input, tx, cancellationToken);
    }

    public async Task RevokeSessionAsync(
        string? refreshTokenHash,
        Guid? sessionId,
        Guid? staffUserId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        StaffSession? session = null;
        if (refreshTokenHash is not null)
        {
            await dbContext.SetLocalConfigsAsync(
                [
                    (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                    (PostgresSessionSettings.SessionRefreshHashSetting, refreshTokenHash),
                ],
                cancellationToken);

            session = await dbContext.StaffSessions
                .Where(s => s.RefreshHash == refreshTokenHash)
                .ForUpdate()
                .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        }
        else if (sessionId.HasValue && staffUserId.HasValue)
        {
            await dbContext.SetLocalConfigsAsync(
                [
                    (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                    (PostgresSessionSettings.StaffUserIdSetting, staffUserId.Value.ToString("D")),
                ],
                cancellationToken);

            session = await dbContext.StaffSessions
                .Where(s => s.Id == sessionId.Value && s.StaffUserId == staffUserId.Value)
                .ForUpdate()
                .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        }

        if (session is null)
        {
            return;
        }

        var revokeReason = session.IsConsumed ? "refresh-reuse" : reason;
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.SessionFamilyIdSetting, session.FamilyId.ToString("D")),
            ],
            CancellationToken.None);

        await dbContext.StaffSessions
            .Where(s => s.FamilyId == session.FamilyId && s.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(s => s.RevokedAt, now)
                    .SetProperty(s => s.RevocationReason, revokeReason),
                CancellationToken.None);

        // Signed out: the family's phones stop receiving pushes now (the dispatcher would refuse them anyway).
        await PushBindingCleanup.DeleteForFamilyAsync(dbContext, session.FamilyId, CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
    }

    public async Task<IReadOnlyList<WorkshopSummaryDto>> GetActiveWorkshopsAsync(
        Guid staffUserId,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.StaffUserIdSetting, staffUserId.ToString("D")),
            ],
            cancellationToken);

        var workshops = await QueryActiveWorkshopsAsync(staffUserId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return workshops;
    }

    private async Task<StaffSession> CreateScopedSessionAsync(
        StaffUser user,
        WorkshopSummaryDto? active,
        string refreshTokenHash,
        DateTimeOffset refreshExpiresAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (active is not null)
        {
            await dbContext.SetLocalConfigAsync(
                PostgresSessionSettings.WorkshopIdSetting,
                active.WorkshopId.ToString("D"),
                cancellationToken);
        }

        var session = StaffSession.Create(
            new SessionCreateInput(
                user.Id,
                active?.WorkshopId,
                user.SecurityVersion,
                refreshTokenHash,
                refreshExpiresAt),
            now);

        dbContext.StaffSessions.Add(session);
        return session;
    }

    private async Task<ErrorOr<SessionIssueResult>> CompleteRotationAsync(
        StaffSession session,
        RotateSessionPersistenceInput input,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken cancellationToken)
    {
        var user = await dbContext.StaffUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == session.StaffUserId, cancellationToken);

        if (user is null || !user.IsActive || !user.EmailVerified || user.SecurityVersion != session.SecurityVersion)
        {
            return GarageErrors.Auth.InvalidRefreshToken;
        }

        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.StaffUserIdSetting, user.Id.ToString("D")),
            ],
            cancellationToken);

        var workshops = await QueryActiveWorkshopsAsync(user.Id, cancellationToken);
        var targetWorkshopId = input.SwitchWorkshopId ?? session.WorkshopId;
        var active = targetWorkshopId.HasValue
            ? workshops.FirstOrDefault(w => w.WorkshopId == targetWorkshopId.Value)
            : null;

        if (targetWorkshopId.HasValue && active is null)
        {
            return input.SwitchWorkshopId.HasValue
                ? GarageErrors.Auth.Forbidden
                : GarageErrors.Auth.InvalidRefreshToken;
        }

        var successor = session.Rotate(
            active?.WorkshopId,
            user.SecurityVersion,
            input.SuccessorRefreshHash,
            input.SuccessorRefreshExpiresAt,
            input.Now);

        // Persist consumption of the old session under the session's own refresh-hash/user scope first,
        // then switch app.workshop_id to the successor's workshop before inserting the new session row.
        await dbContext.SaveChangesAsync(cancellationToken);
        if (successor.WorkshopId != session.WorkshopId)
        {
            // Switched workshop: pushes for the old workshop stop; the phone registers again for the new one.
            await PushBindingCleanup.DeleteFamilyOutsideWorkshopAsync(dbContext, session.FamilyId, successor.WorkshopId, cancellationToken);
        }

        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            successor.WorkshopId?.ToString("D") ?? string.Empty,
            cancellationToken);

        dbContext.StaffSessions.Add(successor);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return new SessionIssueResult(user, successor, active, workshops);
    }

    private async Task RevokeFamilyForReuseAsync(Guid familyId, DateTimeOffset now)
    {
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.SessionFamilyIdSetting, familyId.ToString("D")),
            ],
            CancellationToken.None);

        await dbContext.StaffSessions
            .Where(s => s.FamilyId == familyId && s.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(s => s.RevokedAt, now)
                    .SetProperty(s => s.RevocationReason, "refresh-reuse"),
                CancellationToken.None);
        await PushBindingCleanup.DeleteForFamilyAsync(dbContext, familyId, CancellationToken.None);
    }

    private Task<List<WorkshopSummaryDto>> QueryActiveWorkshopsAsync(
        Guid staffUserId,
        CancellationToken cancellationToken) =>
        (from member in dbContext.WorkshopMembers.AsNoTracking()
         join workshop in dbContext.Workshops.AsNoTracking() on member.WorkshopId equals workshop.Id
         where member.StaffUserId == staffUserId && member.Status == MembershipStatus.Active
         orderby workshop.Name
         select new WorkshopSummaryDto(workshop.Id, workshop.Name, member.Role, member.Id, workshop.TimeZone))
        .ToListAsync(cancellationToken);

    private static WorkshopSummaryDto? ResolveActiveWorkshop(
        List<WorkshopSummaryDto> workshops,
        Guid? preferredWorkshopId)
    {
        if (preferredWorkshopId.HasValue)
        {
            return workshops.FirstOrDefault(w => w.WorkshopId == preferredWorkshopId.Value);
        }

        return workshops.Count == 1 ? workshops[0] : null;
    }
}
