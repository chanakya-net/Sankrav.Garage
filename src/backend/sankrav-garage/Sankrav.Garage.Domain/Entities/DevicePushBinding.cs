namespace Sankrav.Garage.Domain.Entities;

public sealed record DevicePushBindingInput(
    Guid BindingId,
    Guid WorkshopId,
    Guid MemberId,
    Guid StaffUserId,
    Guid SessionFamilyId,
    Guid InstallationId,
    string Token,
    string TokenHash);

/// <summary>
/// One phone installation's push registration for one member in one workshop, tied to the session family that
/// registered it. An installation has at most one binding, and an FCM token belongs to at most one binding.
/// The token is a secret: it is stored to send pushes and is never returned or logged.
/// </summary>
public sealed class DevicePushBinding
{
    public const int TokenMaxLength = 4096;
    public const string AndroidPlatform = "Android";

    private DevicePushBinding()
    {
    }

    /// <summary>Chosen by the phone for every registration; a newer registration always has a new one.</summary>
    public Guid BindingId { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid MemberId { get; private set; }
    public Guid StaffUserId { get; private set; }
    public Guid SessionFamilyId { get; private set; }
    public Guid InstallationId { get; private set; }
    public string Token { get; private set; } = string.Empty;

    /// <summary>SHA-256 of the token (hex), so a token can be found and made unique without comparing secrets.</summary>
    public string TokenHash { get; private set; } = string.Empty;
    public string Platform { get; private set; } = AndroidPlatform;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static DevicePushBinding Create(DevicePushBindingInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new DevicePushBinding
        {
            BindingId = input.BindingId,
            WorkshopId = input.WorkshopId,
            MemberId = input.MemberId,
            StaffUserId = input.StaffUserId,
            SessionFamilyId = input.SessionFamilyId,
            InstallationId = input.InstallationId,
            Token = input.Token,
            TokenHash = input.TokenHash,
            Platform = AndroidPlatform,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>True when this row is exactly the registration described (an identical replay).</summary>
    public bool IsSameRegistration(DevicePushBindingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return BindingId == input.BindingId
            && WorkshopId == input.WorkshopId
            && MemberId == input.MemberId
            && StaffUserId == input.StaffUserId
            && SessionFamilyId == input.SessionFamilyId
            && InstallationId == input.InstallationId
            && string.Equals(TokenHash, input.TokenHash, StringComparison.OrdinalIgnoreCase);
    }

    public void Touch(DateTimeOffset now) => UpdatedAt = now;

    public override string ToString() => nameof(DevicePushBinding);
}
