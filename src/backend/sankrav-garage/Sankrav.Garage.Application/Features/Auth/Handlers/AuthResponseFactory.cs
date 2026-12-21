using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;

namespace Sankrav.Garage.Application.Features.Auth.Handlers;

public static class AuthResponseFactory
{
    public static AuthSessionResponse Create(
        SessionIssueResult issued,
        string refreshPlaintext,
        IAccessTokenIssuer tokenIssuer,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(issued);
        ArgumentNullException.ThrowIfNull(tokenIssuer);
        var access = tokenIssuer.Issue(
            new AccessTokenInput(
                issued.Session.Id,
                issued.User.Id,
                issued.User.DisplayName,
                issued.User.Email,
                issued.User.SecurityVersion,
                issued.ActiveWorkshop?.WorkshopId,
                issued.ActiveWorkshop?.Role,
                issued.ActiveWorkshop?.MemberId),
            now);

        var userDto = new StaffUserDto(
            issued.User.Id,
            issued.User.DisplayName,
            issued.User.Email,
            issued.User.Phone,
            issued.User.EmailVerified);

        return new AuthSessionResponse(
            access.AccessToken,
            refreshPlaintext,
            access.ExpiresAt,
            issued.Session.ExpiresAt,
            issued.Session.Id,
            userDto,
            issued.ActiveWorkshop,
            issued.Workshops,
            access.SignOutToken,
            issued.Session.FamilyId,
            issued.Session.SecondFactor);
    }
}
