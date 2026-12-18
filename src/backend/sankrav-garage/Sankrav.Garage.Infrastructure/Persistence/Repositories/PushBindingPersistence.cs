using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Push.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Push registrations. One binding per installation and one per FCM token across all workshops: a registration
/// deletes whatever the installation or the token was bound to (in any workshop, for any account) and inserts the
/// new binding, in one transaction, under advisory locks on the installation and the token so concurrent
/// registrations for one installation run one after the other. Lock order: workshop_members (FOR SHARE) →
/// staff_sessions (FOR SHARE) → advisory locks → device_push_tokens, the same direction as member removal and
/// sign-out, which change the member or session first and then delete bindings.
/// </summary>
internal sealed class PushBindingPersistence(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
    : IPushBindingPersistence
{
    public async Task<ErrorOr<Success>> RegisterAsync(RegisterPushBindingInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var workshopId = input.Scope.WorkshopId;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        // Re-checked under shared locks: removal, a role change or sign-out waits for this registration and then
        // deletes the binding it made, so a registration can never outlive the membership or session behind it.
        var member = await dbContext.WorkshopMembers
            .Where(m => m.WorkshopId == workshopId && m.Id == input.Scope.MemberId)
            .ForShare()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (member is null || !member.IsActive || member.StaffUserId != input.StaffUserId || member.Role != input.Scope.Role)
        {
            return GarageErrors.Push.MemberInactive;
        }

        var session = await dbContext.StaffSessions
            .Where(s => s.Id == input.SessionId && s.StaffUserId == input.StaffUserId && s.WorkshopId == workshopId)
            .ForShare()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (session is null || !session.IsUsable(input.Now))
        {
            return GarageErrors.Push.SessionInvalid;
        }

        var binding = new DevicePushBindingInput(
            input.BindingId,
            workshopId,
            member.Id,
            input.StaffUserId,
            session.FamilyId,
            input.InstallationId,
            input.Token,
            PushTokenHash.Compute(input.Token));
        await LockInstallationAndTokenAsync(binding, cancellationToken);
        return await ReplaceAsync(binding, tx, input.Now, cancellationToken);
    }

    public async Task UnregisterAsync(UnregisterPushBindingInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.StaffUserIdSetting, input.StaffUserId.ToString("D")),
            ],
            cancellationToken);

        var familyId = await dbContext.StaffSessions
            .AsNoTracking()
            .Where(s => s.Id == input.SessionId && s.StaffUserId == input.StaffUserId)
            .Select(s => (Guid?)s.FamilyId)
            .SingleOrDefaultAsync(cancellationToken);
        if (familyId is { } family)
        {
            // Conditional on the binding ID: a delayed delete for an old binding never removes a newer registration
            // of the same installation, which always has a new binding ID.
            await dbContext.DevicePushBindings
                .Where(b => b.InstallationId == input.InstallationId
                    && b.BindingId == input.BindingId
                    && b.StaffUserId == input.StaffUserId
                    && b.SessionFamilyId == family)
                .ExecuteDeleteAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    private async Task<ErrorOr<Success>> ReplaceAsync(
        DevicePushBindingInput binding,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Step out of the workshop scope for this installation's and this token's rows only (any workshop), so the
        // earlier binding is replaced even when it belongs to another account or workshop.
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.PushInstallationIdSetting, binding.InstallationId.ToString("D")),
                (PostgresSessionSettings.PushTokenHashSetting, binding.TokenHash),
            ],
            cancellationToken);
        var existing = dbContext.DevicePushBindings
            .Where(b => b.InstallationId == binding.InstallationId || b.TokenHash == binding.TokenHash);
        var rows = await existing.AsNoTracking().ToListAsync(cancellationToken);
        var replay = rows.Count == 1 && rows[0].IsSameRegistration(binding);
        if (!replay && rows.Count > 0)
        {
            await existing.ExecuteDeleteAsync(cancellationToken);
        }

        // Back into the workshop scope, clearing the replacement settings so nothing later in this transaction can
        // see another workshop's binding through them.
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, binding.WorkshopId.ToString("D")),
                (PostgresSessionSettings.PushInstallationIdSetting, string.Empty),
                (PostgresSessionSettings.PushTokenHashSetting, string.Empty),
            ],
            cancellationToken);
        if (replay)
        {
            await dbContext.DevicePushBindings
                .Where(b => b.WorkshopId == binding.WorkshopId && b.BindingId == binding.BindingId)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.UpdatedAt, now), cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return Result.Success;
        }

        dbContext.DevicePushBindings.Add(DevicePushBinding.Create(binding, now));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceFailures.IsUniqueViolation(ex))
        {
            // Installation and token are serialized by the advisory locks, so only a binding ID already used by
            // another installation can collide here.
            return GarageErrors.Push.BindingConflict;
        }

        await tx.CommitAsync(cancellationToken);
        return Result.Success;
    }

    /// <summary>Transaction-scoped advisory locks, always taken in ascending key order so two registrations cannot deadlock.</summary>
    private async Task LockInstallationAndTokenAsync(DevicePushBindingInput binding, CancellationToken cancellationToken)
    {
        var keys = new[]
        {
            AdvisoryKey("push-installation:" + binding.InstallationId.ToString("D")),
            AdvisoryKey("push-token:" + binding.TokenHash),
        };
        Array.Sort(keys);
        foreach (var key in keys)
        {
            await dbContext.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", cancellationToken);
        }
    }

    private static long AdvisoryKey(string text) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>The FCM token is only ever compared through its SHA-256.</summary>
internal static class PushTokenHash
{
    public static string Compute(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>
/// Deletes bindings when what made them deliverable ends. The dispatcher re-checks all of this before every send, so
/// these deletes are tidiness and fast invalidation, not the only guard.
/// </summary>
internal static class PushBindingCleanup
{
    /// <summary>Sign-out, refresh reuse: every binding of the session family, in any workshop.</summary>
    /// <remarks>Needs app.workshop_id empty and app.session_family_id (or app.staff_user_id) set.</remarks>
    public static Task<int> DeleteForFamilyAsync(GarageDbContext dbContext, Guid familyId, CancellationToken cancellationToken) =>
        dbContext.DevicePushBindings.Where(b => b.SessionFamilyId == familyId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Password reset: every binding of the staff user. Needs app.workshop_id empty and app.staff_user_id set.</summary>
    public static Task<int> DeleteForUserAsync(GarageDbContext dbContext, Guid staffUserId, CancellationToken cancellationToken) =>
        dbContext.DevicePushBindings.Where(b => b.StaffUserId == staffUserId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Member removed or role changed: the member's bindings. Needs app.workshop_id set to the workshop.</summary>
    public static Task<int> DeleteForMemberAsync(
        GarageDbContext dbContext,
        Guid workshopId,
        Guid memberId,
        CancellationToken cancellationToken) =>
        dbContext.DevicePushBindings
            .Where(b => b.WorkshopId == workshopId && b.MemberId == memberId)
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>
    /// A refresh that switched workshop: the family's bindings for other workshops stop (the phone registers again
    /// for the new one). Needs app.workshop_id empty and app.staff_user_id set.
    /// </summary>
    public static Task<int> DeleteFamilyOutsideWorkshopAsync(
        GarageDbContext dbContext,
        Guid familyId,
        Guid? workshopId,
        CancellationToken cancellationToken) =>
        dbContext.DevicePushBindings
            .Where(b => b.SessionFamilyId == familyId && b.WorkshopId != workshopId)
            .ExecuteDeleteAsync(cancellationToken);
}
