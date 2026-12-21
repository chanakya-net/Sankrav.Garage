using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Infrastructure.Persistence.JobBook;
using Sankrav.Garage.Infrastructure.Persistence.Workshops;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Workshop creation. Lock order: workshop_creation_keys (claim insert) → insert workshops / workshop_members /
/// staff_sessions. A replay instead locks the workshop and membership FOR SHARE in the same order as a role change or removal.
/// </summary>
internal sealed partial class WorkshopPersistence
{
    public async Task<ErrorOr<CreateWorkshopPersistenceResult>> CreateWorkshopWithOwnerAsync(
        CreateWorkshopPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var parent = await ReadParentAsync(input, cancellationToken);
        if (parent is { Uncertain: true })
        {
            if (!await protection.ReadyAsync(cancellationToken))
            {
                return GarageErrors.Auth.Unavailable;
            }

            // A missing event may have revoked this very session.
            parent = await ReadParentAsync(input, cancellationToken);
        }

        if (parent is null)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        if (!parent.Session.SecondFactor)
        {
            return GarageErrors.Auth.SecondFactor;
        }

        if (parent.Uncertain || !await protection.EnsureAsync(parent.Link, cancellationToken))
        {
            return GarageErrors.Auth.Unavailable;
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var stream = await state.LockAsync(parent.Link.Subject, cancellationToken);
        if (stream.Uncertain || stream.Quarantined)
        {
            return GarageErrors.Auth.Unavailable;
        }

        await state.UserScopeAsync(input.CreatorStaffUserId, cancellationToken);
        if (!await evidence.Valid(input.Now).AnyAsync(e => e.Session.Id == input.SessionId, cancellationToken)
            || !await protection.MarkAsync(parent.Link.Id, input.Now, cancellationToken))
        {
            return GarageErrors.Auth.Unauthorized;
        }

        return await CreateOrReplayAsync(tx, input with { Proof = parent.Session.Proof() }, cancellationToken);
    }

    private async Task<ErrorOr<CreateWorkshopPersistenceResult>> CreateOrReplayAsync(
        IDbContextTransaction tx, CreateWorkshopPersistenceInput input, CancellationToken cancellationToken)
    {
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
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

        if (input.RequestKey is { } requestKey)
        {
            var claim = await WorkshopCreationKeyLedger.ClaimAsync(
                dbContext,
                new WorkshopCreationKeyClaimInput(user.Id, requestKey.Key, requestKey.Fingerprint, input.Workshop.Id, input.Now),
                cancellationToken);

            if (claim.Outcome == RequestKeyClaimOutcome.Mismatch)
            {
                return GarageErrors.Workshop.RequestKeyReused;
            }

            if (claim.Outcome == RequestKeyClaimOutcome.Replay)
            {
                return await ReplayCreatedWorkshopAsync(tx, user, claim.ResultId, input, cancellationToken);
            }
        }

        var owner = WorkshopMember.Create(input.Workshop.Id, user.Id, WorkshopRole.Owner, input.Now);
        dbContext.Workshops.Add(input.Workshop);
        dbContext.WorkshopMembers.Add(owner);
        return await IssueCreationSessionAsync(tx, user, owner, (input.Workshop, false), input, cancellationToken);
    }

    /// <summary>
    /// Returns the workshop this user's key made, with a session issued now for this caller. The caller must still
    /// be an active member: someone removed since gets the same refusal as a changed request, so the reply says
    /// nothing about the workshop. The session carries the member's current role, not the role at creation.
    /// </summary>
    private async Task<ErrorOr<CreateWorkshopPersistenceResult>> ReplayCreatedWorkshopAsync(
        IDbContextTransaction tx,
        StaffUser user,
        Guid workshopId,
        CreateWorkshopPersistenceInput input,
        CancellationToken cancellationToken)
    {
        await dbContext.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, workshopId.ToString("D"), cancellationToken);

        // The session FK needs a workshop lock. Take it before the membership to avoid a cycle with removal.
        var workshop = await dbContext.Workshops
            .Where(w => w.Id == workshopId)
            .ForShare()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        var member = await dbContext.WorkshopMembers
            .Where(m => m.WorkshopId == workshopId && m.StaffUserId == user.Id && m.Status == MembershipStatus.Active)
            .ForShare()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (member is null || workshop is null)
        {
            return GarageErrors.Workshop.RequestKeyReused;
        }

        return await IssueCreationSessionAsync(tx, user, member, (workshop, true), input, cancellationToken);
    }

    private async Task<CreateWorkshopPersistenceResult> IssueCreationSessionAsync(
        IDbContextTransaction tx,
        StaffUser user,
        WorkshopMember member,
        (Workshop Workshop, bool Replayed) result,
        CreateWorkshopPersistenceInput input,
        CancellationToken cancellationToken)
    {
        var workshop = result.Workshop;
        var session = NewSession(user, workshop.Id, input);
        dbContext.StaffSessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken);

        await dbContext.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, string.Empty, cancellationToken);
        var workshops = await QueryActiveWorkshopsAsync(user.Id, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        var active = new WorkshopSummaryDto(workshop.Id, workshop.Name, member.Role, member.Id, workshop.TimeZone);
        return new CreateWorkshopPersistenceResult(
            workshop,
            new SessionIssueResult(user, session, active, workshops),
            result.Replayed);
    }

    private static StaffSession NewSession(StaffUser user, Guid workshopId, CreateWorkshopPersistenceInput input) =>
        StaffSession.Create(
            new SessionCreateInput(
                user.Id,
                workshopId,
                user.SecurityVersion,
                input.RefreshTokenHash,
                input.RefreshExpiresAt),
            input.Now).Bind(input.Proof!);

    private async Task<Identity.Evidence?> ReadParentAsync(CreateWorkshopPersistenceInput input, CancellationToken ct)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);
        await state.UserScopeAsync(input.CreatorStaffUserId, ct);
        var result = await evidence.Valid(input.Now)
            .SingleOrDefaultAsync(e => e.Session.Id == input.SessionId && e.Session.StaffUserId == input.CreatorStaffUserId, ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
