using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;

namespace Sankrav.Garage.Application.Features.Push.Abstractions;

/// <summary>A push registration, already checked for shape. Who registers comes from the session, never the body.</summary>
public sealed record RegisterPushBindingInput(
    WorkshopScope Scope,
    Guid StaffUserId,
    Guid SessionId,
    Guid InstallationId,
    Guid BindingId,
    string Token,
    DateTimeOffset Now)
{
    public override string ToString() => nameof(RegisterPushBindingInput);
}

public sealed record UnregisterPushBindingInput(
    Guid StaffUserId,
    Guid SessionId,
    Guid InstallationId,
    Guid BindingId);

public interface IPushBindingPersistence
{
    /// <summary>
    /// Replaces whatever this installation (or this token) was bound to with the new binding, atomically and one
    /// registration per installation at a time. Refuses a member no longer active or a session no longer usable.
    /// </summary>
    Task<ErrorOr<Success>> RegisterAsync(RegisterPushBindingInput input, CancellationToken cancellationToken);

    /// <summary>Deletes the binding only when installation, binding, staff user and session family all match.</summary>
    Task UnregisterAsync(UnregisterPushBindingInput input, CancellationToken cancellationToken);
}
