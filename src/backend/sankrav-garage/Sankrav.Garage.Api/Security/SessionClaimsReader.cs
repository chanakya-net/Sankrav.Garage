using System.Globalization;
using System.Security.Claims;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Security;

namespace Sankrav.Garage.Api.Security;

public static class SessionClaimsReader
{
    public const string LiveAuthorityItemKey = "Garage.LiveAuthority";

    public static bool TryRead(ClaimsPrincipal? principal, out SessionClaims? claims)
    {
        claims = null;
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (!TryReadGuid(principal, GarageClaimTypes.Subject, out var staffUserId)
            || !TryReadGuid(principal, GarageClaimTypes.SessionId, out var sessionId)
            || !TryReadLong(principal, GarageClaimTypes.SecurityVersion, out var securityVersion))
        {
            return false;
        }

        var rawWorkshopId = principal.FindFirstValue(GarageClaimTypes.WorkshopId);
        var rawRole = principal.FindFirstValue(GarageClaimTypes.WorkshopRole);

        Guid? workshopId = null;
        WorkshopRole? role = null;

        if (!string.IsNullOrWhiteSpace(rawWorkshopId) || !string.IsNullOrWhiteSpace(rawRole))
        {
            if (!Guid.TryParse(rawWorkshopId, out var parsedWorkshop)
                || !Enum.TryParse<WorkshopRole>(rawRole, ignoreCase: false, out var parsedRole)
                || !Enum.IsDefined(parsedRole))
            {
                return false;
            }

            workshopId = parsedWorkshop;
            role = parsedRole;
        }

        claims = new SessionClaims(sessionId, staffUserId, securityVersion, workshopId, role);
        return true;
    }

    private static bool TryReadGuid(ClaimsPrincipal principal, string claimType, out Guid value)
    {
        var raw = principal.FindFirstValue(claimType);
        return Guid.TryParse(raw, out value);
    }

    private static bool TryReadLong(ClaimsPrincipal principal, string claimType, out long value)
    {
        var raw = principal.FindFirstValue(claimType);
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}

public sealed class HttpCurrentStaffContext(IHttpContextAccessor httpContextAccessor) : ICurrentStaffContext
{
    private SessionClaims? ReadClaims()
    {
        var context = httpContextAccessor.HttpContext;
        return context is not null && SessionClaimsReader.TryRead(context.User, out var claims) ? claims : null;
    }

    private LiveSessionAuthorityResult? ReadLiveAuthority() =>
        httpContextAccessor.HttpContext?.Items.TryGetValue(SessionClaimsReader.LiveAuthorityItemKey, out var value) == true
            ? value as LiveSessionAuthorityResult
            : null;

    public bool IsAuthenticated => ReadClaims() is not null;
    public Guid StaffUserId => ReadClaims()?.StaffUserId ?? Guid.Empty;
    public Guid SessionId => ReadClaims()?.SessionId ?? Guid.Empty;
    public long SecurityVersion => ReadClaims()?.SecurityVersion ?? 0;
    public Guid? WorkshopId => ReadClaims()?.WorkshopId;
    public WorkshopRole? WorkshopRole => ReadLiveAuthority()?.LiveRole ?? ReadClaims()?.WorkshopRole;
    public Guid? MemberId => ReadLiveAuthority()?.ActiveMemberId;
}
