using ErrorOr;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Abstractions.Security;

/// <summary>
/// The signed-in member acting inside the session's active workshop.
/// </summary>
public sealed record WorkshopScope(Guid WorkshopId, Guid MemberId, WorkshopRole Role)
{
    /// <summary>Advisers and up see every job; mechanics see only jobs assigned to them.</summary>
    public bool SeesAllJobs => RolePermissions.HasPermission(Role, GarageAction.JobCreateShareDeliver);

    /// <summary>The ageing alert is for managers and owners.</summary>
    public bool SeesAgeingAlert => RolePermissions.HasPermission(Role, GarageAction.JobReopenCancelCorrect);

    public JobActor Actor => new(MemberId, Role);
}

public static class WorkshopScopeExtensions
{
    public static ErrorOr<WorkshopScope> ResolveWorkshopScope(this ICurrentStaffContext currentStaff)
    {
        ArgumentNullException.ThrowIfNull(currentStaff);
        if (!currentStaff.IsAuthenticated
            || currentStaff.WorkshopId is not { } workshopId
            || currentStaff.MemberId is not { } memberId
            || currentStaff.WorkshopRole is not { } role)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        return new WorkshopScope(workshopId, memberId, role);
    }
}
