using ErrorOr;

namespace Sankrav.Garage.Domain.Errors;

/// <summary>Errors for stage 5: lines, estimates, approvals, work entries and handover.</summary>
public static partial class GarageErrors
{
    public static class Line
    {
        public static Error NotFound => Error.NotFound("Line.NotFound", "The requested line could not be found on this job.");

        public static Error InvalidDescription => Error.Validation(
            "Line.InvalidDescription",
            "Describe the part or labour in 1 to 200 characters.");

        public static Error InvalidReason => Error.Validation(
            "Line.InvalidReason",
            "Why it is needed and what happens if it is not done must each be 10 to 500 characters.");

        public static Error InvalidUnit => Error.Validation("Line.InvalidUnit", "The unit must be 1 to 16 characters.");

        public static Error InvalidQuantity => Error.Validation(
            "Line.InvalidQuantity",
            "Quantity must be above zero, below 100,000 and have at most three decimals.");

        public static Error InvalidPrice => Error.Validation("Line.InvalidPrice", "The price is out of range.");

        public static Error PricesHidden => Error.Forbidden(
            "Line.PricesHidden",
            "Prices are hidden from mechanics in this workshop. Use a favourite or leave the price for an adviser.");

        public static Error FavouriteNotFound => Error.NotFound("Line.FavouriteNotFound", "The favourite could not be found.");

        public static Error HasWork => Error.Conflict(
            "Line.HasWork",
            "Work is already recorded on this line. Record a correction instead of removing it.");
    }

    public static class Estimate
    {
        public static Error NoPricedLines => Error.Validation(
            "Estimate.NoPricedLines",
            "Add at least one priced line before making an estimate.");

        public static Error NotFound => Error.NotFound("Estimate.NotFound", "The estimate version could not be found.");

        public static Error NotLatest => Error.Conflict(
            "Estimate.NotLatest",
            "A newer estimate version exists. Send the newest one.");

        public static Error NothingToApprove => Error.Validation(
            "Estimate.NothingToApprove",
            "Nothing in this estimate needs the customer's approval.");

        public static Error ReasonsMissing => Error.Validation(
            "Estimate.ReasonsMissing",
            "Every item that needs approval must say why it is needed and what happens if it is not done.");
    }

    public static class Approval
    {
        public static Error CustomerEmailRequired => Error.Validation(
            "Approval.CustomerEmailRequired",
            "The customer has no email address and cannot get WhatsApp messages. Ask by phone or in person and record the answer.");

        public static Error CustomerPhoneTooShort => Error.Validation(
            "Approval.CustomerPhoneTooShort",
            "The customer's phone number needs at least 6 digits for the identity check.");

        public static Error RequestNotFound => Error.NotFound(
            "Approval.RequestNotFound",
            "The approval request could not be found.");

        public static Error RequestNotOpen => Error.Conflict(
            "Approval.RequestNotOpen",
            "This approval request has already ended.");

        public static Error AlreadyAnswered => Error.Conflict(
            "Approval.AlreadyAnswered",
            "This estimate version has already been answered.");

        public static Error DecisionIncomplete => Error.Validation(
            "Approval.DecisionIncomplete",
            "Answer every item, approve or decline, before saving.");

        public static Error InvalidComment => Error.Validation(
            "Approval.InvalidComment",
            "A comment of 5 to 500 characters is required.");

        public static Error InvalidApprover => Error.Validation(
            "Approval.InvalidApprover",
            "Record who agreed, in 1 to 160 characters.");

        public static Error InvalidEvidenceNote => Error.Validation(
            "Approval.InvalidEvidenceNote",
            "The evidence note must be at most 200 characters.");

        public static Error PricesHidden => Error.Forbidden(
            "Approval.PricesHidden",
            "Prices are hidden from mechanics in this workshop. Ask an adviser to send the estimate for approval.");

        public static Error CancelForbidden => Error.Forbidden(
            "Approval.CancelForbidden",
            "Only the sender or an adviser can cancel this request.");
    }

    public static class Work
    {
        public static Error InvalidEntry => Error.Validation(
            "Work.InvalidEntry",
            "Record a quantity above zero, or a correction with a reason of 3 to 300 characters.");

        public static Error EntryIdTaken => Error.Conflict(
            "Work.EntryIdTaken",
            "This entry ID was already used for different work.");

        public static Error DeclinedNeedsConfirmation => Error.Conflict(
            "Work.DeclinedNeedsConfirmation",
            "The customer declined this work. Confirm to record it anyway.");

        public static Error NegativeTotal => Error.Validation(
            "Work.NegativeTotal",
            "A correction cannot take the line's total below zero.");
    }

    public static class Completion
    {
        /// <summary>Metadata key under which "lines need approval" carries the IDs of the lines that block completion.</summary>
        public const string LineIdsMetadataKey = "lineIds";

        public static Error LinesNeedApproval => Error.Conflict(
            "Completion.LinesNeedApproval",
            "Some charged lines are not covered by an approval.");

        /// <summary>"Lines need approval", naming the lines so the screen can show which ones.</summary>
        public static Error LinesNeedApprovalFor(IReadOnlyCollection<Guid> lineIds) =>
            Error.Conflict(
                "Completion.LinesNeedApproval",
                "Some charged lines are not covered by an approval.",
                new Dictionary<string, object> { [LineIdsMetadataKey] = lineIds.ToArray() });

        public static Error DifferenceReasonRequired => Error.Validation(
            "Completion.DifferenceReasonRequired",
            "Explain the difference from the approved estimate in 3 to 500 characters.");

        public static Error NothingCharged => Error.Validation(
            "Completion.NothingCharged",
            "Record the work done before completing the job.");

        public static Error NotCompleted => Error.Conflict(
            "Completion.NotCompleted",
            "Complete the job and freeze its summary before delivery.");

        public static Error InvalidBillNumber => Error.Validation(
            "Completion.InvalidBillNumber",
            "The bill number must be at most 40 characters.");
    }

    public static class Favourite
    {
        public static Error NotFound => Error.NotFound("Favourite.NotFound", "The favourite could not be found.");
    }
}
