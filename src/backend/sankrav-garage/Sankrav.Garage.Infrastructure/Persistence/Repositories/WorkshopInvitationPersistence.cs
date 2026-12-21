using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

internal sealed partial class WorkshopPersistence
{
    public async Task<ErrorOr<CreatedInvitationResult>> CreateInvitationAsync(
        CreateInvitationPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            input.WorkshopId.ToString("D"),
            cancellationToken);

        var workshop = await dbContext.Workshops
            .Where(w => w.Id == input.WorkshopId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (workshop is null)
        {
            return GarageErrors.Workshop.NotFound;
        }

        var caller = await FindLiveOwnerAsync(input.WorkshopId, input.CallerStaffUserId, cancellationToken);
        if (caller is null)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        if (await IsAlreadyActiveEmailMemberAsync(input.WorkshopId, input.TargetEmail, cancellationToken))
        {
            return GarageErrors.Member.AlreadyActive;
        }

        var invitation = StaffInvitation.Create(
            new InvitationCreateInput(
                input.WorkshopId,
                caller.Value.MemberId,
                input.TargetEmail,
                input.Role,
                input.ExpiresAt),
            input.Now);

        dbContext.StaffInvitations.Add(invitation);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return new CreatedInvitationResult(invitation, workshop.Name, caller.Value.DisplayName);
    }

    public async Task<IReadOnlyList<StaffInvitationDto>> ListInvitationsAsync(
        Guid workshopId,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigAsync(
            PostgresSessionSettings.WorkshopIdSetting,
            workshopId.ToString("D"),
            cancellationToken);

        var rows = await dbContext.StaffInvitations
            .AsNoTracking()
            .Where(i => i.WorkshopId == workshopId)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new StaffInvitationDto(
                i.Id,
                i.WorkshopId,
                i.MaskedEmail,
                i.Role,
                i.ExpiresAt,
                i.AcceptedAt,
                i.RevokedAt,
                i.CreatedAt,
                i.MaskedEmail,
                i.DeliveryState))
            .ToListAsync(cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return rows;
    }

    public async Task<ErrorOr<Success>> WithdrawAsync(Guid workshopId, Guid invitationId, Guid owner, CancellationToken ct)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);
        await dbContext.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, workshopId.ToString("D"), ct);
        if (await FindLiveOwnerAsync(workshopId, owner, ct) is null)
        {
            return GarageErrors.Auth.Forbidden;
        }

        var invitation = await dbContext.StaffInvitations.Where(i => i.Id == invitationId && i.WorkshopId == workshopId)
            .ForUpdate().LockSingleOrDefaultAsync(dbContext, ct);
        if (invitation is null || invitation.AcceptedAt.HasValue)
        {
            return GarageErrors.Invitation.InvalidOrExpired;
        }

        invitation.Revoke(DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Result.Success;
    }

    private async Task<(Guid MemberId, string DisplayName)?> FindLiveOwnerAsync(
        Guid workshopId,
        Guid staffUserId,
        CancellationToken cancellationToken)
    {
        var row = await (
            from member in dbContext.WorkshopMembers.AsNoTracking()
            join user in dbContext.StaffUsers.AsNoTracking() on member.StaffUserId equals user.Id
            where member.WorkshopId == workshopId
                && member.StaffUserId == staffUserId
                && member.Status == MembershipStatus.Active
                && member.Role == WorkshopRole.Owner
            select new { member.Id, user.DisplayName })
            .SingleOrDefaultAsync(cancellationToken);

        return row is null ? null : (row.Id, row.DisplayName);
    }

    private Task<bool> IsAlreadyActiveEmailMemberAsync(
        Guid workshopId,
        string email,
        CancellationToken cancellationToken)
    {
        var normalized = StaffUser.NormalizeEmail(email);
        return (
            from member in dbContext.WorkshopMembers.AsNoTracking()
            join user in dbContext.StaffUsers.AsNoTracking() on member.StaffUserId equals user.Id
            where member.WorkshopId == workshopId
                && member.Status == MembershipStatus.Active
                && user.EmailNormalized == normalized
            select member.Id)
            .AnyAsync(cancellationToken);
    }
}
