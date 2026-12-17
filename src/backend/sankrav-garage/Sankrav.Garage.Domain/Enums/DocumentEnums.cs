namespace Sankrav.Garage.Domain.Enums;

public enum DocumentKind
{
    Intake = 1,
    Estimate = 2,
    Completion = 3,
}

public enum DocumentCodeEmailStatus
{
    Queued = 1,
    Sent = 2,
    Failed = 3,
}

public enum DocumentLinkEndReason
{
    Expired = 1,
    Delivered = 2,
    Revoked = 3,
}
