using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class RolePermissionsTests
{
    [Theory]
    // Owner: all 6 permissions allowed
    [InlineData(WorkshopRole.Owner, GarageAction.WorkshopManage, true)]
    [InlineData(WorkshopRole.Owner, GarageAction.StaffManage, true)]
    [InlineData(WorkshopRole.Owner, GarageAction.SubscriptionAndLinkManage, true)]
    [InlineData(WorkshopRole.Owner, GarageAction.JobReopenCancelCorrect, true)]
    [InlineData(WorkshopRole.Owner, GarageAction.JobCreateShareDeliver, true)]
    [InlineData(WorkshopRole.Owner, GarageAction.JobWorkExecute, true)]
    // Manager: job reopen/cancel/correct + create/share/deliver + work execute
    [InlineData(WorkshopRole.Manager, GarageAction.WorkshopManage, false)]
    [InlineData(WorkshopRole.Manager, GarageAction.StaffManage, false)]
    [InlineData(WorkshopRole.Manager, GarageAction.SubscriptionAndLinkManage, false)]
    [InlineData(WorkshopRole.Manager, GarageAction.JobReopenCancelCorrect, true)]
    [InlineData(WorkshopRole.Manager, GarageAction.JobCreateShareDeliver, true)]
    [InlineData(WorkshopRole.Manager, GarageAction.JobWorkExecute, true)]
    // Adviser: create/share/deliver + work execute
    [InlineData(WorkshopRole.Adviser, GarageAction.WorkshopManage, false)]
    [InlineData(WorkshopRole.Adviser, GarageAction.StaffManage, false)]
    [InlineData(WorkshopRole.Adviser, GarageAction.SubscriptionAndLinkManage, false)]
    [InlineData(WorkshopRole.Adviser, GarageAction.JobReopenCancelCorrect, false)]
    [InlineData(WorkshopRole.Adviser, GarageAction.JobCreateShareDeliver, true)]
    [InlineData(WorkshopRole.Adviser, GarageAction.JobWorkExecute, true)]
    // Mechanic: work execute only
    [InlineData(WorkshopRole.Mechanic, GarageAction.WorkshopManage, false)]
    [InlineData(WorkshopRole.Mechanic, GarageAction.StaffManage, false)]
    [InlineData(WorkshopRole.Mechanic, GarageAction.SubscriptionAndLinkManage, false)]
    [InlineData(WorkshopRole.Mechanic, GarageAction.JobReopenCancelCorrect, false)]
    [InlineData(WorkshopRole.Mechanic, GarageAction.JobCreateShareDeliver, false)]
    [InlineData(WorkshopRole.Mechanic, GarageAction.JobWorkExecute, true)]
    public void RolePermissionMatrix_MatchesStage1Specification(
        WorkshopRole role,
        GarageAction action,
        bool expectedAllowed)
    {
        Assert.Equal(expectedAllowed, RolePermissions.HasPermission(role, action));
    }

    [Fact]
    public void UnknownRole_HasZeroPermissions()
    {
        var unknown = (WorkshopRole)999;
        Assert.Empty(RolePermissions.GetPermissions(unknown));
        Assert.False(RolePermissions.HasPermission(unknown, GarageAction.JobWorkExecute));
    }
}
