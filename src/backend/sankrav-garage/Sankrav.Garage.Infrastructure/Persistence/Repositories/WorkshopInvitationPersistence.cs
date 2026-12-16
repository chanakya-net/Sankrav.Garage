using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

public sealed partial class WorkshopPersistence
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
                input.TokenHash,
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
                i.Email,
                i.Role,
                i.ExpiresAt,
                i.AcceptedAt,
                i.RevokedAt,
                i.CreatedAt))
            .ToListAsync(cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return rows;
    }

    public async Task<ErrorOr<SessionIssueResult>> AcceptInvitationAsync(
        AcceptInvitationPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);

        var invitation = await LockPendingInvitationAsync(input.TokenHash, input.Now, cancellationToken);
        if (invitation is null)
        {
            return GarageErrors.Invitation.InvalidOrExpired;
        }

        var userResult = await ResolveInvitedUserAsync(invitation, input, cancellationToken);
        if (userResult.IsError)
        {
            return userResult.Errors;
        }

        var result = await FinalizeAcceptedInvitationAsync(invitation, userResult.Value, input, cancellationToken);
        if (result.IsError)
        {
            return result.Errors;
        }

        await tx.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<StaffInvitation?> LockPendingInvitationAsync(
        string tokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.InvitationTokenHashSetting, tokenHash),
            ],
            cancellationToken);

        var invitation = await dbContext.StaffInvitations
            .Where(i => i.TokenHash == tokenHash)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        return invitation is not null && invitation.IsPending(now) ? invitation : null;
    }

    private async Task<ErrorOr<SessionIssueResult>> FinalizeAcceptedInvitationAsync(
        StaffInvitation invitation,
        StaffUser user,
        AcceptInvitationPersistenceInput input,
        CancellationToken cancellationToken)
    {
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, invitation.WorkshopId.ToString("D")),
                (PostgresSessionSettings.StaffUserIdSetting, user.Id.ToString("D")),
            ],
            cancellationToken);

        var alreadyActive = await dbContext.WorkshopMembers
            .AsNoTracking()
            .AnyAsync(
                m => m.WorkshopId == invitation.WorkshopId
                    && m.StaffUserId == user.Id
                    && m.Status == MembershipStatus.Active,
                cancellationToken);

        if (alreadyActive)
        {
            return GarageErrors.Member.AlreadyActive;
        }

        var accepted = invitation.Accept(user.Id, input.Now);
        if (accepted.IsError)
        {
            return accepted.Errors;
        }

        var member = WorkshopMember.Create(invitation.WorkshopId, user.Id, invitation.Role, input.Now);
        var session = StaffSession.Create(
            new SessionCreateInput(
                user.Id,
                invitation.WorkshopId,
                user.SecurityVersion,
                input.RefreshTokenHash,
                input.RefreshExpiresAt),
            input.Now);

        dbContext.WorkshopMembers.Add(member);
        dbContext.StaffSessions.Add(session);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceFailures.IsUniqueViolation(ex))
        {
            dbContext.ChangeTracker.Clear();
            return GarageErrors.Invitation.SignInRequired;
        }

        await dbContext.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, string.Empty, cancellationToken);
        var workshops = await QueryActiveWorkshopsAsync(user.Id, cancellationToken);
        var active = workshops.Single(w => w.WorkshopId == invitation.WorkshopId);
        return new SessionIssueResult(user, session, active, workshops);
    }

    private async Task<ErrorOr<StaffUser>> ResolveInvitedUserAsync(
        StaffInvitation invitation,
        AcceptInvitationPersistenceInput input,
        CancellationToken cancellationToken)
    {
        if (input.AuthenticatedStaffUserId.HasValue)
        {
            var authed = await dbContext.StaffUsers
                .Where(u => u.Id == input.AuthenticatedStaffUserId.Value)
                .ForUpdate()
                .LockSingleOrDefaultAsync(dbContext, cancellationToken);

            if (authed is null || !authed.IsActive)
            {
                return GarageErrors.Auth.Unauthorized;
            }

            if (!string.Equals(authed.EmailNormalized, invitation.EmailNormalized, StringComparison.Ordinal))
            {
                return GarageErrors.Invitation.EmailMismatch;
            }

            authed.MarkEmailVerified(input.Now);
            return authed;
        }

        var existing = await dbContext.StaffUsers
            .Where(u => u.EmailNormalized == invitation.EmailNormalized)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (existing is not null)
        {
            return GarageErrors.Invitation.SignInRequired;
        }

        if (string.IsNullOrWhiteSpace(input.DisplayName) || string.IsNullOrWhiteSpace(input.PasswordHash))
        {
            return GarageErrors.Invitation.AccountRegistrationRequired;
        }

        var created = StaffUser.CreateWithEmail(
            input.DisplayName,
            invitation.Email,
            input.PasswordHash,
            emailVerified: true,
            input.Now);

        dbContext.StaffUsers.Add(created);
        return created;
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
