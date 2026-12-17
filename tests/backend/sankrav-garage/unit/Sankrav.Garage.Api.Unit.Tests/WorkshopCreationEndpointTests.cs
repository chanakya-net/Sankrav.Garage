using System.Reflection;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class WorkshopCreationEndpointTests
{
    [Fact]
    public void CreateWorkshop_KeepsItsAccessRuleAndRateLimitPolicy()
    {
        var action = typeof(WorkshopsController).GetMethod(nameof(WorkshopsController.CreateWorkshop))!;

        // Adding the request key changed neither who may call it nor how it is rate limited (no per-action budget).
        Assert.NotNull(action.GetCustomAttribute<RequireSignedInAttribute>());
        Assert.Null(action.GetCustomAttribute<GarageRateLimitAttribute>());
        Assert.Equal(typeof(CreateWorkshopRequest), action.GetParameters()[0].ParameterType);
    }

    [Fact]
    public void CreateWorkshopRequest_KeyIsOptional_SoExistingClientsKeepWorking()
    {
        var request = new CreateWorkshopRequest("Apex", "999", "Road 1");
        Assert.Null(request.RequestKey);
    }
}
