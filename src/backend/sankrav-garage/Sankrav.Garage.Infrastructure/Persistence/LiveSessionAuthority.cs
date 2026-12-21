using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Identity;

namespace Sankrav.Garage.Infrastructure.Persistence;

internal sealed class LiveSessionAuthority(
    GarageDbContext dbContext, SessionEvidence evidence, TimeProvider timeProvider) : ILiveSessionAuthority
{
    public async Task<LiveSessionAuthorityResult> ValidateAsync(SessionClaims claims, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var match = await ReadAsync(claims, cancellationToken);
        if (match is null)
        {
            return new(false);
        }

        var result = match.Evidence;
        if (result.Uncertain || result.Session.StatusVerifiedAt <= timeProvider.GetUtcNow().AddSeconds(-300))
        {
            if (!await evidence.CheckAsync(result, cancellationToken))
            {
                return new(false);
            }

            // Re-read local authority after waiting for status. Another session on the same SID can
            // still be active while this membership was removed or this token rotated.
            match = await ReadAsync(claims, cancellationToken);
            if (match is null || match.Evidence.Session.StatusVerifiedAt <= timeProvider.GetUtcNow().AddSeconds(-300))
            {
                return new(false);
            }
        }

        return new(true, match.MemberId, claims.WorkshopRole);
    }

    private sealed record Match(Evidence Evidence, Guid? MemberId);

    private async Task<Match?> ReadAsync(SessionClaims claims, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.StaffUserIdSetting, claims.StaffUserId.ToString("D")),
                (PostgresSessionSettings.WorkshopIdSetting, claims.WorkshopId?.ToString("D") ?? string.Empty),
            ], cancellationToken);

        var query = evidence.Valid(timeProvider.GetUtcNow()).Where(e =>
            e.Session.Id == claims.SessionId && e.Session.StaffUserId == claims.StaffUserId
            && e.Session.WorkshopId == claims.WorkshopId && e.Session.SecurityVersion == claims.SecurityVersion);
        var scoped = claims.WorkshopId is not null;
        if (scoped != claims.WorkshopRole.HasValue)
        {
            return null;
        }

        var read = scoped
            ? from row in query
              join member in dbContext.WorkshopMembers.AsNoTracking() on row.Session.StaffUserId equals member.StaffUserId
              where member.WorkshopId == claims.WorkshopId && member.Status == MembershipStatus.Active
                && member.Role == claims.WorkshopRole && (member.Role != WorkshopRole.Owner || row.Session.SecondFactor)
              select new Match(row, member.Id)
            : query.Select(row => new Match(row, null));
        var match = await read.SingleOrDefaultAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return match;
    }
}
