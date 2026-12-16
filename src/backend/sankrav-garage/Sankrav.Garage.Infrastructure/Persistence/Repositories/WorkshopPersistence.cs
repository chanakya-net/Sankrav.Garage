using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

public sealed partial class WorkshopPersistence(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts) : IWorkshopPersistence
{
    public async Task<ErrorOr<CreateWorkshopPersistenceResult>> CreateWorkshopWithOwnerAsync(
        CreateWorkshopPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.StaffUserIdSetting, input.CreatorStaffUserId.ToString("D")),
                (PostgresSessionSettings.WorkshopIdSetting, input.Workshop.Id.ToString("D")),
            ],
            cancellationToken);

        var user = await dbContext.StaffUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == input.CreatorStaffUserId, cancellationToken);

        if (user is null || !user.IsActive || !user.EmailVerified)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        var owner = WorkshopMember.Create(input.Workshop.Id, user.Id, WorkshopRole.Owner, input.Now);
        var session = StaffSession.Create(
            new SessionCreateInput(
                user.Id,
                input.Workshop.Id,
                user.SecurityVersion,
                input.RefreshTokenHash,
                input.RefreshExpiresAt),
            input.Now);

        dbContext.Workshops.Add(input.Workshop);
        dbContext.WorkshopMembers.Add(owner);
        dbContext.StaffSessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken);

        await dbContext.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, string.Empty, cancellationToken);
        var workshops = await QueryActiveWorkshopsAsync(user.Id, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        var active = new WorkshopSummaryDto(input.Workshop.Id, input.Workshop.Name, owner.Role, owner.Id);
        return new CreateWorkshopPersistenceResult(
            input.Workshop,
            new SessionIssueResult(user, session, active, workshops));
    }

    public async Task<Workshop?> GetWorkshopAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            workshopId.ToString("D"),
            cancellationToken);

        var workshop = await dbContext.Workshops
            .AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == workshopId, cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return workshop;
    }

    public async Task<ErrorOr<Workshop>> UpdateWorkshopAsync(
        Guid workshopId,
        WorkshopProfileInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            workshopId.ToString("D"),
            cancellationToken);

        var workshop = await dbContext.Workshops
            .Where(w => w.Id == workshopId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (workshop is null)
        {
            return GarageErrors.Workshop.NotFound;
        }

        var updated = workshop.UpdateProfile(input, now);
        if (updated.IsError)
        {
            return updated.Errors;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return workshop;
    }

    public async Task<IReadOnlyList<WorkshopMemberDto>> ListMembersAsync(
        Guid workshopId,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            workshopId.ToString("D"),
            cancellationToken);

        var members = await (
            from member in dbContext.WorkshopMembers.AsNoTracking()
            join user in dbContext.StaffUsers.AsNoTracking() on member.StaffUserId equals user.Id
            where member.WorkshopId == workshopId
            orderby member.Status, member.Role, user.DisplayName
            select new WorkshopMemberDto(
                member.Id,
                member.StaffUserId,
                user.DisplayName,
                user.Email,
                user.Phone,
                member.Role,
                member.Status,
                member.CreatedAt,
                member.RemovedAt))
            .ToListAsync(cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return members;
    }

    public async Task<ErrorOr<WorkshopMemberDto>> ChangeMemberRoleAsync(
        Guid workshopId,
        Guid callerStaffUserId,
        Guid memberId,
        WorkshopRole newRole,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            workshopId.ToString("D"),
            cancellationToken);

        var locked = await LockWorkshopAndMemberAsync(workshopId, callerStaffUserId, memberId, cancellationToken);
        if (locked.IsError)
        {
            return locked.Errors;
        }

        var member = locked.Value;
        var roleUnchanged = member.IsActive && member.Role == newRole;
        if (member.IsActive && member.Role == WorkshopRole.Owner && newRole != WorkshopRole.Owner
            && await CountActiveOwnersAsync(workshopId, cancellationToken) <= 1)
        {
            return GarageErrors.Member.LastOwnerProtected;
        }

        if (!roleUnchanged)
        {
            var changed = member.ChangeRole(newRole, now);
            if (changed.IsError)
            {
                return changed.Errors;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            _ = await RevokeMemberWorkshopSessionsAsync(workshopId, member.StaffUserId, "role-changed", now, cancellationToken);
        }

        var user = await dbContext.StaffUsers
            .AsNoTracking()
            .SingleAsync(u => u.Id == member.StaffUserId, cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return new WorkshopMemberDto(
            member.Id,
            member.StaffUserId,
            user.DisplayName,
            user.Email,
            user.Phone,
            member.Role,
            member.Status,
            member.CreatedAt,
            member.RemovedAt);
    }

    public async Task<ErrorOr<Success>> RemoveMemberAsync(
        Guid workshopId,
        Guid callerStaffUserId,
        Guid memberId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            workshopId.ToString("D"),
            cancellationToken);

        var locked = await LockWorkshopAndMemberAsync(workshopId, callerStaffUserId, memberId, cancellationToken);
        if (locked.IsError)
        {
            return locked.Errors;
        }

        var member = locked.Value;
        if (member.IsActive && member.Role == WorkshopRole.Owner
            && await CountActiveOwnersAsync(workshopId, cancellationToken) <= 1)
        {
            return GarageErrors.Member.LastOwnerProtected;
        }

        var removed = member.Remove(now);
        if (removed.IsError)
        {
            return removed.Errors;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        _ = await RevokeMemberWorkshopSessionsAsync(workshopId, member.StaffUserId, "member-removed", now, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    private async Task<ErrorOr<WorkshopMember>> LockWorkshopAndMemberAsync(
        Guid workshopId,
        Guid callerStaffUserId,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        var workshop = await dbContext.Workshops
            .Where(w => w.Id == workshopId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (workshop is null)
        {
            return GarageErrors.Workshop.NotFound;
        }

        // Re-verify the acting caller under the workshop lock so an in-flight request from a
        // concurrently removed or demoted owner cannot mutate membership after losing access.
        var caller = await dbContext.WorkshopMembers
            .AsNoTracking()
            .Where(m => m.WorkshopId == workshopId && m.StaffUserId == callerStaffUserId)
            .OrderByDescending(m => m.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (caller is null || !caller.IsActive)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        if (caller.Role != WorkshopRole.Owner)
        {
            return GarageErrors.Auth.Forbidden;
        }

        var member = await dbContext.WorkshopMembers
            .Where(m => m.WorkshopId == workshopId && m.Id == memberId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        return member is null ? GarageErrors.Member.NotFound : member;
    }

    private Task<int> CountActiveOwnersAsync(Guid workshopId, CancellationToken cancellationToken) =>
        dbContext.WorkshopMembers
            .AsNoTracking()
            .CountAsync(
                m => m.WorkshopId == workshopId
                    && m.Status == MembershipStatus.Active
                    && m.Role == WorkshopRole.Owner,
                cancellationToken);

    private Task<int> RevokeMemberWorkshopSessionsAsync(
        Guid workshopId,
        Guid staffUserId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        dbContext.StaffSessions
            .Where(s => s.WorkshopId == workshopId && s.StaffUserId == staffUserId && s.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(s => s.RevokedAt, now)
                    .SetProperty(s => s.RevocationReason, reason),
                cancellationToken);

    private Task<List<WorkshopSummaryDto>> QueryActiveWorkshopsAsync(
        Guid staffUserId,
        CancellationToken cancellationToken) =>
        (from member in dbContext.WorkshopMembers.AsNoTracking()
         join workshop in dbContext.Workshops.AsNoTracking() on member.WorkshopId equals workshop.Id
         where member.StaffUserId == staffUserId && member.Status == MembershipStatus.Active
         orderby workshop.Name
         select new WorkshopSummaryDto(workshop.Id, workshop.Name, member.Role, member.Id))
        .ToListAsync(cancellationToken);
}
