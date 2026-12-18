using ErrorOr;

namespace Sankrav.Garage.Domain.Errors;

public static partial class GarageErrors
{
    /// <summary>Errors from registering a phone for push notifications (POST /api/devices/push-token).</summary>
    public static class Push
    {
        public static Error InvalidToken => Error.Validation(
            "Push.InvalidToken",
            "The push token must be 1 to 4096 characters.");

        public static Error UnsupportedPlatform => Error.Validation(
            "Push.UnsupportedPlatform",
            "Only Android devices can register for push notifications.");

        public static Error InvalidInstallation => Error.Validation(
            "Push.InvalidInstallation",
            "The installation ID is required.");

        public static Error InvalidBinding => Error.Validation(
            "Push.InvalidBinding",
            "The binding ID is required.");

        /// <summary>The body names a workshop other than the session's active workshop, or the session has none.</summary>
        public static Error WorkshopMismatch => Error.Forbidden(
            "Push.WorkshopMismatch",
            "Push notifications can only be turned on for the workshop you are signed in to.");

        /// <summary>The caller is no longer an active member of the workshop.</summary>
        public static Error MemberInactive => Error.Forbidden(
            "Push.MemberInactive",
            "You are no longer a member of this workshop.");

        /// <summary>The caller's session was signed out, revoked, refreshed or has expired while registering.</summary>
        public static Error SessionInvalid => Error.Unauthorized(
            "Push.SessionInvalid",
            "Your session has ended. Sign in again.");

        /// <summary>The binding ID is already used by another installation.</summary>
        public static Error BindingConflict => Error.Conflict(
            "Push.BindingConflict",
            "This binding ID is already in use. Register again with a new one.");
    }
}
