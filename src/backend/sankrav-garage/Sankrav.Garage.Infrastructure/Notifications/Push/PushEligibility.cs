using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Persistence.Repositories;

namespace Sankrav.Garage.Infrastructure.Notifications.Push;

/// <summary>
/// The send-time re-check, read inside the claiming transaction. A push goes out only when all of these still hold:
/// the alert exists, is for the delivery's member and is still unread (a hint for an alert already read on another
/// device or in the PWA is pointless); the binding still exists (it is the installation's current
/// one) and belongs to that member; the member is active and is the binding's staff user; the binding's session
/// family is live in this workshop; and the member can see the alert's job now, by the same rule as the job book and
/// the alert list (<see cref="JobQueries.CanSee"/>), so a mechanic moved off the job gets nothing.
/// </summary>
/// <remarks>
/// A session family is live when at least one of its sessions is in this workshop, not revoked, not consumed, not
/// past its refresh expiry, and carries the user's current security version, and the user is active and verified:
/// the same conditions <c>LiveSessionAuthority</c> applies to a request.
/// </remarks>
internal sealed class PushEligibility
{
    private Dictionary<Guid, AlertFacts> _alerts = [];
    private Dictionary<Guid, DevicePushBinding> _bindings = [];
    private Dictionary<Guid, WorkshopMember> _members = [];
    private Dictionary<Guid, Job> _jobs = [];
    private HashSet<(Guid FamilyId, Guid StaffUserId)> _liveFamilies = [];
    private Guid _workshopId;

    public static async Task<PushEligibility> LoadAsync(
        GarageDbContext dbContext,
        Guid workshopId,
        IReadOnlyCollection<PushDelivery> due,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var alertIds = due.Select(d => d.AlertId).Distinct().ToArray();
        var bindingIds = due.Select(d => d.BindingId).Distinct().ToArray();
        var alerts = await dbContext.StaffAlerts
            .AsNoTracking()
            .Where(a => a.WorkshopId == workshopId && alertIds.Contains(a.Id))
            .Select(a => new AlertFacts(a.Id, a.MemberId, a.JobId, a.ReadAt != null))
            .ToListAsync(cancellationToken);
        var bindings = await dbContext.DevicePushBindings
            .AsNoTracking()
            .Where(b => b.WorkshopId == workshopId && bindingIds.Contains(b.BindingId))
            .ToListAsync(cancellationToken);
        var memberIds = alerts.Select(a => a.MemberId).Distinct().ToArray();
        var jobIds = alerts.Select(a => a.JobId).Distinct().ToArray();
        var members = await dbContext.WorkshopMembers
            .AsNoTracking()
            .Where(m => m.WorkshopId == workshopId && memberIds.Contains(m.Id))
            .ToListAsync(cancellationToken);
        var jobs = await dbContext.Jobs
            .AsNoTracking()
            .Where(j => j.WorkshopId == workshopId && jobIds.Contains(j.Id))
            .ToListAsync(cancellationToken);
        var familyIds = bindings.Select(b => b.SessionFamilyId).Distinct().ToArray();
        var live = await (
            from session in dbContext.StaffSessions.AsNoTracking()
            join user in dbContext.StaffUsers.AsNoTracking() on session.StaffUserId equals user.Id
            where session.WorkshopId == workshopId
                && familyIds.Contains(session.FamilyId)
                && session.RevokedAt == null
                && session.ConsumedAt == null
                && session.ExpiresAt > now
                && session.SecurityVersion == user.SecurityVersion
                && user.IsActive
                && user.EmailVerified
            select new { session.FamilyId, session.StaffUserId })
            .Distinct()
            .ToListAsync(cancellationToken);

        return new PushEligibility
        {
            _workshopId = workshopId,
            _alerts = alerts.ToDictionary(a => a.Id),
            _bindings = bindings.ToDictionary(b => b.BindingId),
            _members = members.ToDictionary(m => m.Id),
            _jobs = jobs.ToDictionary(j => j.Id),
            _liveFamilies = live.Select(f => (f.FamilyId, f.StaffUserId)).ToHashSet(),
        };
    }

    public DevicePushBinding? Binding(Guid bindingId) => _bindings.GetValueOrDefault(bindingId);

    /// <summary>Why this push must not go out now, or null when it may.</summary>
    public string? Refusal(PushDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (!_alerts.TryGetValue(delivery.AlertId, out var alert) || alert.MemberId != delivery.MemberId)
        {
            return "AlertNotForMember";
        }

        if (alert.IsRead)
        {
            return "AlertRead";
        }

        if (!_bindings.TryGetValue(delivery.BindingId, out var binding) || binding.MemberId != delivery.MemberId)
        {
            return "BindingReplaced";
        }

        if (!_members.TryGetValue(alert.MemberId, out var member)
            || member.Status != MembershipStatus.Active
            || member.StaffUserId != binding.StaffUserId)
        {
            return "MemberInactive";
        }

        if (!_liveFamilies.Contains((binding.SessionFamilyId, binding.StaffUserId)))
        {
            return "SessionEnded";
        }

        var scope = new WorkshopScope(_workshopId, member.Id, member.Role);
        return _jobs.TryGetValue(alert.JobId, out var job) && JobQueries.CanSee(scope, job) ? null : "JobNotVisible";
    }

    private sealed record AlertFacts(Guid Id, Guid MemberId, Guid JobId, bool IsRead);
}
