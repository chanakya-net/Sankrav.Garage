using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Infrastructure.Persistence;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

public sealed class AuthPersistence(
    GarageDbContext dbContext,
    IOpaqueTokenPrimitives tokens,
    DatabaseLockTimeouts lockTimeouts) : IAuthPersistence
{
    public Task<StaffUser?> FindUserByEmailAsync(string emailNormalized, CancellationToken cancellationToken) =>
        dbContext.StaffUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.EmailNormalized == emailNormalized, cancellationToken);

    public Task<StaffUser?> FindUserByIdAsync(Guid staffUserId, CancellationToken cancellationToken) =>
        dbContext.StaffUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == staffUserId, cancellationToken);

    public async Task<bool> RegisterUserWithCodeAsync(
        StaffUser user,
        AuthVerificationCode code,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        dbContext.StaffUsers.Add(user);
        dbContext.AuthVerificationCodes.Add(code);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (PersistenceFailures.IsUniqueViolation(ex))
        {
            await tx.RollbackAsync(CancellationToken.None);
            dbContext.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<bool> UpdateUnverifiedRegistrationWithCodeAsync(
        UpdateUnverifiedRegistrationInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var user = await dbContext.StaffUsers
            .Where(u => u.Id == input.StaffUserId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (user is null || user.EmailVerified || !user.IsActive)
        {
            await tx.RollbackAsync(cancellationToken);
            return false;
        }

        await dbContext.AuthVerificationCodes
            .Where(c =>
                c.StaffUserId == user.Id
                && c.Purpose == VerificationPurpose.EmailVerification
                && c.ConsumedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(c => c.ConsumedAt, input.Now),
                cancellationToken);

        user.UpdateUnverifiedRegistration(input.DisplayName, input.PasswordHash, input.Phone, input.Now);
        dbContext.AuthVerificationCodes.Add(input.VerificationCode);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }

    public async Task SaveVerificationCodeAsync(AuthVerificationCode code, CancellationToken cancellationToken)
    {
        dbContext.AuthVerificationCodes.Add(code);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<ErrorOr<SessionIssueResult>> VerifyEmailAndCreateSessionAsync(
        VerifyEmailPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var user = await dbContext.StaffUsers
            .Where(u => u.EmailNormalized == input.EmailNormalized)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (user is null || !user.IsActive)
        {
            return GarageErrors.Auth.InvalidVerificationCode;
        }

        var codeRecord = await dbContext.AuthVerificationCodes
            .Where(c => c.StaffUserId == user.Id && c.Purpose == VerificationPurpose.EmailVerification)
            .OrderByDescending(c => c.CreatedAt)
            .Take(1)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (codeRecord is null || !codeRecord.IsUsable(input.Now))
        {
            return GarageErrors.Auth.InvalidVerificationCode;
        }

        var expectedHash = tokens.HashVerificationCode(user.Id, VerificationPurpose.EmailVerification, input.Code);
        if (!tokens.FixedTimeEqualsHex(expectedHash, codeRecord.CodeHash))
        {
            codeRecord.RecordFailedAttempt();
            await dbContext.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
            return GarageErrors.Auth.InvalidVerificationCode;
        }

        codeRecord.Consume(input.Now);
        user.MarkEmailVerified(input.Now);

        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.StaffUserIdSetting, user.Id.ToString("D")),
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
            ],
            cancellationToken);

        var workshops = await QueryActiveWorkshopsAsync(user.Id, cancellationToken);
        var active = workshops.Count == 1 ? workshops[0] : null;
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
                input.RefreshTokenHash,
                input.RefreshExpiresAt),
            input.Now);

        dbContext.StaffSessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return new SessionIssueResult(user, session, active, workshops);
    }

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
                input.RefreshTokenHash,
                input.RefreshExpiresAt),
            input.Now);

        dbContext.StaffSessions.Add(session);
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

        await tx.CommitAsync(CancellationToken.None);
    }

    public async Task<ErrorOr<Success>> ConfirmPasswordResetAsync(
        ConfirmPasswordResetPersistenceInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var user = await dbContext.StaffUsers
            .Where(u => u.EmailNormalized == input.EmailNormalized)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (user is null || !user.IsActive)
        {
            return GarageErrors.Auth.InvalidVerificationCode;
        }

        var codeRecord = await dbContext.AuthVerificationCodes
            .Where(c => c.StaffUserId == user.Id && c.Purpose == VerificationPurpose.PasswordReset)
            .OrderByDescending(c => c.CreatedAt)
            .Take(1)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (codeRecord is null || !codeRecord.IsUsable(input.Now))
        {
            return GarageErrors.Auth.InvalidVerificationCode;
        }

        var expectedHash = tokens.HashVerificationCode(user.Id, VerificationPurpose.PasswordReset, input.Code);
        if (!tokens.FixedTimeEqualsHex(expectedHash, codeRecord.CodeHash))
        {
            codeRecord.RecordFailedAttempt();
            await dbContext.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
            return GarageErrors.Auth.InvalidVerificationCode;
        }

        codeRecord.Consume(input.Now);
        user.UpdatePassword(input.NewPasswordHash, input.Now);
        await dbContext.SaveChangesAsync(cancellationToken);

        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.StaffUserIdSetting, user.Id.ToString("D")),
            ],
            cancellationToken);

        await dbContext.StaffSessions
            .Where(s => s.StaffUserId == user.Id && s.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(s => s.RevokedAt, input.Now)
                    .SetProperty(s => s.RevocationReason, "password-reset"),
                cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return Result.Success;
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
    }

    private Task<List<WorkshopSummaryDto>> QueryActiveWorkshopsAsync(
        Guid staffUserId,
        CancellationToken cancellationToken) =>
        (from member in dbContext.WorkshopMembers.AsNoTracking()
         join workshop in dbContext.Workshops.AsNoTracking() on member.WorkshopId equals workshop.Id
         where member.StaffUserId == staffUserId && member.Status == MembershipStatus.Active
         orderby workshop.Name
         select new WorkshopSummaryDto(workshop.Id, workshop.Name, member.Role, member.Id))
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
