using ErrorOr;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Errors;

public static partial class GarageErrors
{
    /// <summary>Errors from sending a WhatsApp message to the customer (POST /api/jobs/{jobId}/messages).</summary>
    public static class Message
    {
        public static Error Off => Error.Conflict(
            "Message.Off",
            "Customer messages are switched off.");

        public static Error PhoneNotIndian => Error.Conflict(
            "Message.PhoneNotIndian",
            "Only Indian mobile numbers can get messages. Correct the customer's number first.");

        public static Error RecipientChanged => Error.Conflict(
            "Message.RecipientChanged",
            "The customer's number changed. Check it and send again.");

        public static Error TemplateUnavailable => Error.Conflict(
            "Message.TemplateUnavailable",
            "This message is not ready to be sent yet.");

        public static Error AlreadySent => Error.Conflict(
            "Message.AlreadySent",
            "This message was already sent to this number.");

        public static Error ConsentDeclined => Error.Conflict(
            "Message.ConsentDeclined",
            "This customer does not want WhatsApp messages. You can change this in the customer's details.");

        public static Error ConsentMissing => Error.Conflict(
            "Message.ConsentMissing",
            "This customer has not been asked about WhatsApp messages. Edit the customer's details to save an answer.");

        public static Error IdTaken => Error.Conflict(
            "Message.IdTaken",
            "This message ID was already used for a different message.");

        public static Error NotNeeded => Error.Conflict(
            "Message.NotNeeded",
            "This message no longer fits the job. Check the job and try again.");

        public static Error TooLateToStop => Error.Conflict(
            "Message.TooLateToStop",
            "This message is already on its way and cannot be stopped.");

        public static Error NotFound => Error.NotFound(
            "Message.NotFound",
            "This message was not found.");

        public static Error For(JobMessageBlock block) =>
            block switch
            {
                JobMessageBlock.JobClosed => Job.Closed,
                JobMessageBlock.PhoneNotIndian => PhoneNotIndian,
                JobMessageBlock.TemplateUnavailable => TemplateUnavailable,
                JobMessageBlock.AlreadySent => AlreadySent,
                JobMessageBlock.ConsentDeclined => ConsentDeclined,
                JobMessageBlock.ConsentMissing => ConsentMissing,
                JobMessageBlock.NotNeeded => NotNeeded,
                _ => Off,
            };
    }
}
