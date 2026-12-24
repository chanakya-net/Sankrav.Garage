namespace Sankrav.Garage.Domain.Enums;

public enum JobWorkStatus
{
    Draft = 1,
    Open = 2,
    InProgress = 3,
    WorkComplete = 4,
    Delivered = 5,
    Cancelled = 6,
}

/// <summary>
/// Reasons for delay are shown next to the status. They are not statuses, so a job can be
/// in progress and waiting at the same time.
/// </summary>
public enum JobDelayReason
{
    None = 0,
    WaitingForApproval = 1,
    WaitingForParts = 2,
}

/// <summary>
/// Every stage 2 job is standalone. Stage 9 adds the connected mode, so no old job needs converting.
/// </summary>
public enum JobMode
{
    Standalone = 1,
}

public enum JobEventKind
{
    Opened = 1,
    IntakeChanged = 2,
    StatusChanged = 3,
    DelayReasonChanged = 4,
    AssignmentChanged = 5,
    NoteAdded = 6,
    PhotoAdded = 7,
    PhotoRemoved = 8,
    DocumentLinkShared = 9,
    DocumentCodeEmailed = 10,
    DocumentCodeEmailFailed = 11,
    DocumentCodeResent = 12,
    DocumentOpenedByCustomer = 13,
    DocumentLinkLocked = 14,
    DocumentLinkExpired = 15,
    DocumentLinkDeletedAfterDelivery = 16,
    DocumentLinkRevoked = 17,
    LineAdded = 18,
    LineChanged = 19,
    LineRemoved = 20,
    EstimateCreated = 21,
    ApprovalRequestSent = 22,
    ApprovalRequestResent = 23,
    ApprovalRequestCancelled = 24,
    ApprovalRequestReplaced = 25,
    ApprovalRequestOpened = 26,
    ApprovalRequestLocked = 27,
    ApprovalRequestExpired = 28,
    ApprovalEmailFailed = 29,
    ApprovalRecorded = 30,
    WorkRecorded = 31,
    WorkCorrected = 32,
    JobCompleted = 33,
    JobDelivered = 34,
    CustomerChanged = 35,
    CustomerMessageRequested = 36,
}
