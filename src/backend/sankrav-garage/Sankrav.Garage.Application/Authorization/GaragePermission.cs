using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Authorization;

public enum GarageAction
{
    WorkshopManage = 1,
    StaffManage = 2,
    SubscriptionAndLinkManage = 3,
    JobReopenCancelCorrect = 4,
    JobCreateShareDeliver = 5,
    JobWorkExecute = 6,
}

public static class RolePermissions
{
    private static readonly IReadOnlySet<GarageAction> OwnerSet = new HashSet<GarageAction>
    {
        GarageAction.WorkshopManage,
        GarageAction.StaffManage,
        GarageAction.SubscriptionAndLinkManage,
        GarageAction.JobReopenCancelCorrect,
        GarageAction.JobCreateShareDeliver,
        GarageAction.JobWorkExecute,
    };

    private static readonly IReadOnlySet<GarageAction> ManagerSet = new HashSet<GarageAction>
    {
        GarageAction.JobReopenCancelCorrect,
        GarageAction.JobCreateShareDeliver,
        GarageAction.JobWorkExecute,
    };

    private static readonly IReadOnlySet<GarageAction> AdviserSet = new HashSet<GarageAction>
    {
        GarageAction.JobCreateShareDeliver,
        GarageAction.JobWorkExecute,
    };

    private static readonly IReadOnlySet<GarageAction> MechanicSet = new HashSet<GarageAction>
    {
        GarageAction.JobWorkExecute,
    };

    public static bool HasPermission(WorkshopRole role, GarageAction action) =>
        GetPermissions(role).Contains(action);

    public static IReadOnlySet<GarageAction> GetPermissions(WorkshopRole role) =>
        role switch
        {
            WorkshopRole.Owner => OwnerSet,
            WorkshopRole.Manager => ManagerSet,
            WorkshopRole.Adviser => AdviserSet,
            WorkshopRole.Mechanic => MechanicSet,
            _ => new HashSet<GarageAction>(),
        };
}
