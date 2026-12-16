using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Authorization;

namespace Sankrav.Garage.Api.Security;

public interface IEndpointAccessDeclaration;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class PublicEndpointAttribute : Attribute, IEndpointAccessDeclaration;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequireSignedInAttribute : Attribute, IEndpointAccessDeclaration;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequireGaragePermissionAttribute(GarageAction action)
    : Attribute, IEndpointAccessDeclaration
{
    public GarageAction Action { get; } = action;
}

public sealed class GaragePermissionFilter(ICurrentStaffContext currentStaff) : IAsyncAuthorizationFilter
{
    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var metadata = context.ActionDescriptor.EndpointMetadata;
        var permissionAttr = metadata.OfType<RequireGaragePermissionAttribute>().LastOrDefault();
        var signedInAttr = metadata.OfType<RequireSignedInAttribute>().LastOrDefault();
        var publicAttr = metadata.OfType<PublicEndpointAttribute>().LastOrDefault();

        if (permissionAttr is null && signedInAttr is null)
        {
            if (publicAttr is null)
            {
                context.Result = CreateErrorResult(
                    context.HttpContext,
                    StatusCodes.Status403Forbidden,
                    "Auth.PermissionNotDeclared",
                    "Access to this endpoint is not configured.");
            }

            return Task.CompletedTask;
        }

        if (!currentStaff.IsAuthenticated)
        {
            context.Result = CreateErrorResult(
                context.HttpContext,
                StatusCodes.Status401Unauthorized,
                "Auth.Unauthorized",
                "Authentication is required.");
            return Task.CompletedTask;
        }

        if (permissionAttr is null)
        {
            return Task.CompletedTask;
        }

        if (!MatchesWorkshopRoute(context, currentStaff.WorkshopId))
        {
            context.Result = CreateErrorResult(
                context.HttpContext,
                StatusCodes.Status403Forbidden,
                "Auth.Forbidden",
                "You do not have access to the requested workshop.");
            return Task.CompletedTask;
        }

        if (!currentStaff.WorkshopRole.HasValue
            || !RolePermissions.HasPermission(currentStaff.WorkshopRole.Value, permissionAttr.Action))
        {
            context.Result = CreateErrorResult(
                context.HttpContext,
                StatusCodes.Status403Forbidden,
                "Auth.Forbidden",
                "You do not have permission to perform this action.");
        }

        return Task.CompletedTask;
    }

    private static bool MatchesWorkshopRoute(AuthorizationFilterContext context, Guid? sessionWorkshopId)
    {
        if (!sessionWorkshopId.HasValue)
        {
            return false;
        }

        if (!context.RouteData.Values.TryGetValue("workshopId", out var raw) || raw is null)
        {
            return true;
        }

        return Guid.TryParse(raw.ToString(), out var routeWorkshopId) && routeWorkshopId == sessionWorkshopId.Value;
    }

    private static ObjectResult CreateErrorResult(HttpContext httpContext, int status, string code, string title)
    {
        var traceId = SafeTraceId.Resolve(httpContext);
        return new ObjectResult(new PublicError(status, code, title, traceId))
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" },
        };
    }
}
