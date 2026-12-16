using ErrorOr;

namespace Sankrav.Garage.Domain.Errors;

public static class GarageErrors
{
    public static class Auth
    {
        public static Error InvalidCredentials => Error.Unauthorized(
            "Auth.InvalidCredentials",
            "The email or password is not valid.");

        public static Error EmailNotVerified => Error.Forbidden(
            "Auth.EmailNotVerified",
            "Verify your email address before signing in.");

        public static Error InvalidVerificationCode => Error.Validation(
            "Auth.InvalidVerificationCode",
            "The verification code is invalid or has expired.");

        public static Error CodeCooldownActive => Error.Custom(
            429,
            "Auth.CodeCooldownActive",
            "Too many incorrect codes. Wait before requesting or trying a new code.");

        public static Error InvalidRefreshToken => Error.Unauthorized(
            "Auth.InvalidRefreshToken",
            "The session has expired or is no longer valid. Sign in again.");

        public static Error AccountInactive => Error.Forbidden(
            "Auth.AccountInactive",
            "This account is no longer active.");

        public static Error Unauthorized => Error.Unauthorized(
            "Auth.Unauthorized",
            "Authentication is required.");

        public static Error Forbidden => Error.Forbidden(
            "Auth.Forbidden",
            "You do not have permission to perform this action.");
    }

    public static class Workshop
    {
        public static Error NotFound => Error.NotFound(
            "Workshop.NotFound",
            "The requested workshop could not be found.");

        public static Error InvalidName => Error.Validation(
            "Workshop.InvalidName",
            "Workshop name is required.");

        public static Error InvalidPhone => Error.Validation(
            "Workshop.InvalidPhone",
            "Workshop phone number is required.");

        public static Error InvalidAddress => Error.Validation(
            "Workshop.InvalidAddress",
            "Workshop address is required.");
    }

    public static class Member
    {
        public static Error NotFound => Error.NotFound(
            "Member.NotFound",
            "The requested workshop member could not be found.");

        public static Error LastOwnerProtected => Error.Conflict(
            "Member.LastOwnerProtected",
            "A workshop must always have at least one active owner.");

        public static Error AlreadyActive => Error.Conflict(
            "Member.AlreadyActive",
            "This person is already an active member of the workshop.");

        public static Error AlreadyRemoved => Error.Conflict(
            "Member.AlreadyRemoved",
            "This member has already been removed.");
    }

    public static class Invitation
    {
        public static Error InvalidOrExpired => Error.Conflict(
            "Invitation.InvalidOrExpired",
            "This invitation has expired or has already been used. Ask the workshop owner for a new invitation.");

        public static Error EmailMismatch => Error.Forbidden(
            "Invitation.EmailMismatch",
            "This invitation belongs to a different email address.");

        public static Error ContactRequired => Error.Validation(
            "Invitation.ContactRequired",
            "An email address is required to send an invitation.");

        public static Error AccountRegistrationRequired => Error.Validation(
            "Invitation.AccountRegistrationRequired",
            "Provide a display name and password to create your account and accept this invitation.");

        public static Error SignInRequired => Error.Unauthorized(
            "Invitation.SignInRequired",
            "Sign in with your existing account to accept this invitation.");
    }
}
