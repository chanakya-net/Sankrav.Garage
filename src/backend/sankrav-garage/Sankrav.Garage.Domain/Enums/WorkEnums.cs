namespace Sankrav.Garage.Domain.Enums;

public enum JobLineKind
{
    Part = 1,
    Labour = 2,
}

/// <summary>
/// The job's approval state, always the answer of the coverage check over its lines. Stored on the job in the same
/// transaction as every change to lines, approvals or work entries, so the job book can show it.
/// </summary>
public enum JobApprovalState
{
    None = 0,
    WaitingForApproval = 1,
    CustomerDeclinedSome = 2,
}

public enum LineApprovalStatus
{
    NotPriced = 1,
    NeedsApproval = 2,
    Covered = 3,
    Declined = 4,
}

public enum LineApprovalNeed
{
    None = 0,
    NewLine = 1,
    MoreQuantity = 2,
    HigherPrice = 3,
    ChangedAfterDecline = 4,
    UsedMoreThanApproved = 5,
}

/// <summary>Set by work entries so an adviser sees what happened. Cleared when the line is covered again.</summary>
public enum JobLineAttention
{
    None = 0,
    UsedOnDeclined = 1,
    UsedWithoutApproval = 2,
}

public enum EstimateLineChange
{
    Unchanged = 0,
    New = 1,
    More = 2,
    Less = 3,
    Dearer = 4,
    Cheaper = 5,
    Removed = 6,
    Reworded = 7,
}

public enum ApprovalDecision
{
    Approved = 1,
    Declined = 2,
    PartlyApproved = 3,
}

public enum ApprovalLineDecision
{
    Approved = 1,
    Declined = 2,
}

public enum ApprovalMethod
{
    OnlineLink = 1,
    Phone = 2,
    InPerson = 3,
    Message = 4,
}

/// <summary>Why an answer was flagged to managers and the owner.</summary>
public enum ApprovalConcern
{
    None = 0,
    SenderChangedContact = 1,
    StaffAddress = 2,
}

public enum ApprovalRequestStatus
{
    Sent = 1,
    Opened = 2,
    Approved = 3,
    Declined = 4,
    PartlyApproved = 5,
    Expired = 6,
    Replaced = 7,
    Cancelled = 8,
    Locked = 9,
}

public enum StaffAlertKind
{
    ApprovalAnswered = 1,
    ApprovalSentByMechanic = 2,
    ApprovalRequestExpired = 3,
    ApprovalRequestLocked = 4,
    AnswerFlagged = 5,
    ApprovalEmailFailed = 6,
}

public enum WorkEntryKind
{
    Used = 1,
    Correction = 2,
}
