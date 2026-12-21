using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Auth.Handlers;

public sealed record RefreshSessionCommand(string RefreshToken, Guid? WorkshopId = null)
{
    public override string ToString() => nameof(RefreshSessionCommand);
}

public sealed class RefreshSessionCommandValidator : AbstractValidator<RefreshSessionCommand>
{
    public RefreshSessionCommandValidator() =>
        RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(256);
}

public sealed class RefreshSessionCommandHandler(
    IAuthPersistence authPersistence,
    IOpaqueTokenPrimitives tokens,
    IAccessTokenIssuer tokenIssuer,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(14);

    public async Task<ErrorOr<AuthSessionResponse>> Handle(
        RefreshSessionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var presentedHash = tokens.HashToken(command.RefreshToken.Trim());
        var successor = tokens.CreateToken();

        var rotated = await authPersistence.RotateSessionAsync(
            new RotateSessionPersistenceInput(
                presentedHash,
                command.WorkshopId,
                successor.Hash,
                now.Add(RefreshLifetime),
                now),
            cancellationToken);

        if (rotated.IsError)
        {
            return rotated.Errors;
        }

        return AuthResponseFactory.Create(rotated.Value, successor.Plaintext, tokenIssuer, now);
    }
}

public sealed record SignOutCommand(string? RefreshToken = null, string? SignOutToken = null)
{
    public override string ToString() => nameof(SignOutCommand);
}

public sealed class SignOutCommandHandler(
    IAuthPersistence authPersistence,
    IOpaqueTokenPrimitives tokens,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider,
    ISignOutTokens signOutTokens)
{
    public async Task<ErrorOr<Success>> Handle(SignOutCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var refreshHash = string.IsNullOrWhiteSpace(command.RefreshToken)
            ? null
            : tokens.HashToken(command.RefreshToken.Trim());

        var sessionId = currentStaff.IsAuthenticated ? currentStaff.SessionId : (Guid?)null;
        var staffUserId = currentStaff.IsAuthenticated ? currentStaff.StaffUserId : (Guid?)null;

        if (command.SignOutToken is not null)
        {
            if (command.SignOutToken.Length is 0 or > 2048 || signOutTokens.Read(command.SignOutToken) is not { } proof)
            {
                return Result.Success;
            }

            refreshHash = null;
            sessionId = proof.SessionId;
            staffUserId = proof.UserId;
        }

        if (refreshHash is null && sessionId is null)
        {
            return Result.Success;
        }

        await authPersistence.RevokeSessionAsync(
            refreshHash,
            sessionId,
            staffUserId,
            "signed-out",
            now,
            cancellationToken);

        return Result.Success;
    }
}

public sealed record GetCurrentStaffQuery;

public sealed class GetCurrentStaffQueryHandler(
    IAuthPersistence authPersistence,
    ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<CurrentStaffResponse>> Handle(
        GetCurrentStaffQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!currentStaff.IsAuthenticated)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        var user = await authPersistence.FindUserByIdAsync(currentStaff.StaffUserId, cancellationToken);
        if (user is null)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        var workshops = await authPersistence.GetActiveWorkshopsAsync(user.Id, cancellationToken);
        var active = currentStaff.WorkshopId.HasValue
            ? workshops.FirstOrDefault(w => w.WorkshopId == currentStaff.WorkshopId.Value)
            : null;

        var userDto = new StaffUserDto(user.Id, user.DisplayName, user.Email, user.Phone, user.EmailVerified);
        return new CurrentStaffResponse(userDto, active, workshops);
    }
}
