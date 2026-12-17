using ErrorOr;

namespace Sankrav.Garage.Domain.Errors;

public static partial class GarageErrors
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

        public static Error InvalidJobAgeingDays => Error.Validation(
            "Workshop.InvalidJobAgeingDays",
            "The ageing alert must be between 1 and 365 days.");

        /// <summary>
        /// The caller already used this key, and it can no longer produce this result for them: either the content
        /// differs, or the workshop it made is no longer theirs. Nothing about the workshop is disclosed.
        /// </summary>
        public static Error RequestKeyReused => Error.Conflict(
            "Workshop.RequestKeyReused",
            "This request key was already used. Check your workshops before trying again.");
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

    public static class Customer
    {
        public static Error NotFound => Error.NotFound(
            "Customer.NotFound",
            "The requested customer could not be found.");

        public static Error InvalidName => Error.Validation(
            "Customer.InvalidName",
            "Customer name is required and must be at most 160 characters.");

        public static Error InvalidPhone => Error.Validation(
            "Customer.InvalidPhone",
            "Customer phone number is required and must contain digits.");

        public static Error InvalidEmail => Error.Validation(
            "Customer.InvalidEmail",
            "Customer email address is not valid.");
    }

    public static class Vehicle
    {
        public static Error NotFound => Error.NotFound(
            "Vehicle.NotFound",
            "The requested vehicle could not be found.");

        public static Error InvalidRegistration => Error.Validation(
            "Vehicle.InvalidRegistration",
            "Registration number is required and must contain letters or digits.");

        public static Error InvalidMakeModel => Error.Validation(
            "Vehicle.InvalidMakeModel",
            "Make and model must be at most 120 characters.");
    }

    public static class Job
    {
        public static Error NotFound => Error.NotFound(
            "Job.NotFound",
            "The requested job could not be found.");

        public static Error RevisionConflict => Error.Conflict(
            "Job.RevisionConflict",
            "Someone else changed this job. Compare both versions and decide what to keep.");

        public static Error InvalidStatusMove => Error.Conflict(
            "Job.InvalidStatusMove",
            "The job cannot move to that status from its current status.");

        public static Error StatusMoveForbidden => Error.Forbidden(
            "Job.StatusMoveForbidden",
            "Your role cannot make this status change.");

        public static Error Closed => Error.Conflict(
            "Job.Closed",
            "This job is closed and can no longer be changed.");

        public static Error RequestKeyReused => Error.Conflict(
            "Job.RequestKeyReused",
            "This request key was already used for a different job.");

        public static Error AssigneeNotFound => Error.Validation(
            "Job.AssigneeNotFound",
            "The selected staff member is not an active member of this workshop.");

        public static Error NoteIdTaken => Error.Conflict(
            "Job.NoteIdTaken",
            "This note ID was already used for a different note.");

        public static Error InvalidNote => Error.Validation(
            "Job.InvalidNote",
            "A note needs an ID and text of at most 4000 characters.");

        public static Error InvalidIntake => Error.Validation(
            "Job.InvalidIntake",
            "Intake values are out of range.");

        public static Error VehicleNotOwnedByCustomer => Error.Validation(
            "Job.VehicleNotOwnedByCustomer",
            "The selected vehicle does not belong to the selected customer.");
    }

    public static class Photo
    {
        public const string BodyIncompleteCode = "Photo.BodyIncomplete";

        public static Error NotFound => Error.NotFound(
            "Photo.NotFound",
            "The photo was not found.");

        public static Error InvalidFile => Error.Validation(
            "Photo.InvalidFile",
            "The file is not an accepted JPEG photo of the allowed size.");

        public static Error TooLarge => Error.Custom(
            413,
            "Photo.TooLarge",
            "The photo is larger than 2 MB.");

        /// <summary>The bytes do not match the length or hash the phone declared. The phone resends.</summary>
        public static Error BodyIncomplete => Error.Validation(
            BodyIncompleteCode,
            "The photo did not arrive complete. It will be sent again.");

        public static Error MetadataPresent => Error.Validation(
            "Photo.MetadataPresent",
            "The photo still carries EXIF, XMP or IPTC data.");

        public static Error InvalidEvidence => Error.Validation(
            "Photo.InvalidEvidence",
            "The time or location sent with the photo is out of range.");

        public static Error IdTaken => Error.Conflict(
            "Photo.IdTaken",
            "Another photo was already saved with this ID.");

        public static Error LimitReached => Error.Conflict(
            "Photo.LimitReached",
            "This job already has the most photos allowed.");

        public static Error StorageUnavailable => Error.Custom(
            503,
            "Photo.StorageUnavailable",
            "Photo storage is unavailable. The photo stays on the phone and is sent later.");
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

    public static class Document
    {
        public static Error NotFound => Error.NotFound(
            "Document.NotFound",
            "The requested document could not be found.");

        public static Error InvalidKind => Error.Validation(
            "Document.InvalidKind",
            "This document kind is not supported yet.");

        public static Error InvalidLanguage => Error.Validation(
            "Document.InvalidLanguage",
            "The selected document language is not supported.");

        public static Error PhotoNotFound => Error.NotFound(
            "Document.PhotoNotFound",
            "One or more chosen photos could not be found on this job.");

        public static Error RequestKeyReused => Error.Conflict(
            "Document.RequestKeyReused",
            "This request key was already used for a different document.");

        public static Error PdfNotReady => Error.Custom(
            503,
            "Document.PdfNotReady",
            "The PDF is not ready yet. Try again shortly.");

        public static Error StorageUnavailable => Error.Custom(
            503,
            "Document.StorageUnavailable",
            "Document storage is temporarily unavailable. Try again shortly.");
    }

    public static class DocumentLink
    {
        public static Error NotFound => Error.NotFound(
            "DocumentLink.NotFound",
            "The requested share link could not be found.");

        public static Error EmailRequired => Error.Validation(
            "DocumentLink.EmailRequired",
            "A valid customer email address is required to create a share link.");

        public static Error InvalidLifetime => Error.Validation(
            "DocumentLink.InvalidLifetime",
            "Link lifetime must be between 1 and 60 days.");

        public static Error InvalidDeliveryDays => Error.Validation(
            "DocumentLink.InvalidDeliveryDays",
            "Delete-after-delivery days must be between 1 and 60.");

        public static Error NotActive => Error.Conflict(
            "DocumentLink.NotActive",
            "This share link is no longer active.");

        public static Error InvalidCode => Error.Unauthorized(
            "DocumentLink.InvalidCode",
            "That code is not right.");

        public static Error Locked => Error.Custom(
            429,
            "DocumentLink.Locked",
            "Too many tries. Try again later or ask the garage.");

        public static Error LockedUntilResend => Error.Custom(
            429,
            "DocumentLink.LockedUntilResend",
            "Too many tries. Ask the garage to send a new access code.");

        public static Error Unavailable => Error.NotFound(
            "DocumentLink.Unavailable",
            "This link is not available.");

        public static Error SessionRequired => Error.Unauthorized(
            "DocumentLink.SessionRequired",
            "Enter the access code to view this document.");
    }

    public static class DocumentSettings
    {
        public static Error InvalidLinkDefaultDays => Error.Validation(
            "DocumentSettings.InvalidLinkDefaultDays",
            "Default link lifetime must be between 1 and 60 days.");

        public static Error InvalidDeleteAfterDeliveryDays => Error.Validation(
            "DocumentSettings.InvalidDeleteAfterDeliveryDays",
            "Delete-after-delivery days must be between 1 and 60.");

        public static Error InvalidApprovalLinkDays => Error.Validation(
            "DocumentSettings.InvalidApprovalLinkDays",
            "Approval links must last between 1 and 14 days.");
    }
}
