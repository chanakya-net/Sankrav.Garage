using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

public sealed partial class AuthPersistence(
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

    public async Task<bool> SaveVerificationCodeIfAllowedAsync(
        Guid staffUserId,
        AuthVerificationCode code,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var user = await dbContext.StaffUsers
            .Where(u => u.Id == staffUserId)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        if (user is null
            || !user.IsActive
            || user.IsCodeCooldownActive(now)
            || (code.Purpose == VerificationPurpose.EmailVerification && user.EmailVerified))
        {
            await tx.RollbackAsync(cancellationToken);
            return false;
        }

        if (code.Purpose == VerificationPurpose.EmailVerification)
        {
            // Keep at most 1 prior live verification code alongside the newly issued one (2 live max)
            // so triggering extra codes cannot multiply brute-force guess probability.
            var olderIds = await dbContext.AuthVerificationCodes
                .Where(c =>
                    c.StaffUserId == user.Id
                    && c.Purpose == VerificationPurpose.EmailVerification
                    && c.ConsumedAt == null)
                .OrderByDescending(c => c.CreatedAt)
                .Skip(1)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);

            if (olderIds.Count > 0)
            {
                await dbContext.AuthVerificationCodes
                    .Where(c => olderIds.Contains(c.Id))
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(c => c.ConsumedAt, now),
                        cancellationToken);
            }
        }

        dbContext.AuthVerificationCodes.Add(code);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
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

        if (user.IsCodeCooldownActive(input.Now))
        {
            return GarageErrors.Auth.CodeCooldownActive;
        }

        var matchResult = await MatchEmailVerificationCodeAsync(user, input.Code, input.Now, tx, cancellationToken);
        if (matchResult.IsError)
        {
            return matchResult.Errors;
        }

        var matched = matchResult.Value;
        _ = await InvalidateActiveCodesAsync(user.Id, VerificationPurpose.EmailVerification, input.Now);
        matched.Consume(input.Now);
        user.MarkEmailVerified(input.Now, input.PasswordHash, matched.PendingDisplayName, matched.PendingPhone);

        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.StaffUserIdSetting, user.Id.ToString("D")),
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
            ],
            cancellationToken);

        var workshops = await QueryActiveWorkshopsAsync(user.Id, cancellationToken);
        var active = workshops.Count == 1 ? workshops[0] : null;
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

        if (user.IsCodeCooldownActive(input.Now))
        {
            return GarageErrors.Auth.CodeCooldownActive;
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
            return await RecordFailedCodeAsync(user, codeRecord, VerificationPurpose.PasswordReset, input.Now, tx);
        }

        _ = await InvalidateActiveCodesAsync(user.Id, VerificationPurpose.PasswordReset, input.Now);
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
        await PushBindingCleanup.DeleteForUserAsync(dbContext, user.Id, cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    private async Task<ErrorOr<AuthVerificationCode>> MatchEmailVerificationCodeAsync(
        StaffUser user,
        string code,
        DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken cancellationToken)
    {
        var candidates = await dbContext.AuthVerificationCodes
            .Where(c =>
                c.StaffUserId == user.Id
                && c.Purpose == VerificationPurpose.EmailVerification
                && c.ConsumedAt == null
                && c.AttemptCount < AuthVerificationCode.MaxAttempts
                && c.ExpiresAt > now)
            .OrderByDescending(c => c.CreatedAt)
            .Take(2)
            .ForUpdate()
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return GarageErrors.Auth.InvalidVerificationCode;
        }

        var expectedHash = tokens.HashVerificationCode(user.Id, VerificationPurpose.EmailVerification, code);
        var matched = candidates.FirstOrDefault(c => tokens.FixedTimeEqualsHex(expectedHash, c.CodeHash));
        if (matched is not null)
        {
            return matched;
        }

        var error = await RecordFailedCodeAsync(user, candidates[0], VerificationPurpose.EmailVerification, now, tx);
        return error.FirstError;
    }

    private async Task<ErrorOr<Success>> RecordFailedCodeAsync(
        StaffUser user,
        AuthVerificationCode codeRecord,
        VerificationPurpose purpose,
        DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx)
    {
        codeRecord.RecordFailedAttempt();
        var cooldownTriggered = user.RecordFailedCodeAttempt(now);
        if (cooldownTriggered)
        {
            _ = await InvalidateActiveCodesAsync(user.Id, purpose, now);
        }

        await dbContext.SaveChangesAsync(CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        return cooldownTriggered
            ? GarageErrors.Auth.CodeCooldownActive
            : GarageErrors.Auth.InvalidVerificationCode;
    }

    private Task<int> InvalidateActiveCodesAsync(Guid staffUserId, VerificationPurpose purpose, DateTimeOffset now) =>
        dbContext.AuthVerificationCodes
            .Where(c => c.StaffUserId == staffUserId && c.Purpose == purpose && c.ConsumedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(c => c.ConsumedAt, now),
                CancellationToken.None);
}
