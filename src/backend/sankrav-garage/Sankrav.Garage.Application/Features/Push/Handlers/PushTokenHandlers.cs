using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Push.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Push.Handlers;

public sealed record RegisterPushTokenCommand(
    string? Token,
    string? Platform,
    Guid InstallationId,
    Guid WorkshopId,
    Guid BindingId)
{
    // The token is a secret: never print it.
    public override string ToString() => nameof(RegisterPushTokenCommand);
}

public sealed record UnregisterPushTokenCommand(Guid InstallationId, Guid BindingId);

public sealed class PushTokenHandler(
    IPushBindingPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<Success>> Handle(RegisterPushTokenCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var token = command.Token?.Trim();
        var invalid = Validate(command, token);
        if (invalid.Count > 0)
        {
            return invalid;
        }

        if (!currentStaff.IsAuthenticated)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        // The body names the workshop only as the requested scope; it must be the session's live workshop, where the
        // caller's membership was checked when the request was authenticated (and is checked again under lock).
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError || scope.Value.WorkshopId != command.WorkshopId)
        {
            return GarageErrors.Push.WorkshopMismatch;
        }

        return await persistence.RegisterAsync(
            new RegisterPushBindingInput(
                scope.Value,
                currentStaff.StaffUserId,
                currentStaff.SessionId,
                command.InstallationId,
                command.BindingId,
                token!,
                timeProvider.GetUtcNow()),
            cancellationToken);
    }

    public async Task<ErrorOr<Success>> Handle(UnregisterPushTokenCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!currentStaff.IsAuthenticated)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        // Always "done" for a signed-in caller: whether anything matched is not revealed.
        if (command.InstallationId != Guid.Empty && command.BindingId != Guid.Empty)
        {
            await persistence.UnregisterAsync(
                new UnregisterPushBindingInput(
                    currentStaff.StaffUserId,
                    currentStaff.SessionId,
                    command.InstallationId,
                    command.BindingId),
                cancellationToken);
        }

        return Result.Success;
    }

    private static List<Error> Validate(RegisterPushTokenCommand command, string? token)
    {
        var errors = new List<Error>();
        if (string.IsNullOrEmpty(token) || token.Length > DevicePushBinding.TokenMaxLength || !IsPrintableAscii(token))
        {
            errors.Add(GarageErrors.Push.InvalidToken);
        }

        if (!string.Equals(command.Platform, DevicePushBinding.AndroidPlatform, StringComparison.Ordinal))
        {
            errors.Add(GarageErrors.Push.UnsupportedPlatform);
        }

        if (command.InstallationId == Guid.Empty)
        {
            errors.Add(GarageErrors.Push.InvalidInstallation);
        }

        if (command.BindingId == Guid.Empty)
        {
            errors.Add(GarageErrors.Push.InvalidBinding);
        }

        return errors;
    }

    /// <summary>
    /// FCM tokens are printable ASCII with no spaces. Anything else (a NUL, which PostgreSQL text cannot hold, other
    /// control characters, inner whitespace, non-ASCII) is refused here as a bad token rather than failing later.
    /// </summary>
    private static bool IsPrintableAscii(string token) => token.All(c => c is >= '!' and <= '~');
}
