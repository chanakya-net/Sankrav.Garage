using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Entities;

public sealed record StaffAlertDetails(
    int? ApprovedCount = null,
    int? DeclinedCount = null,
    string? CustomerComment = null,
    int? EstimateVersion = null,
    Guid? RequestId = null,
    Guid? ApprovalId = null);

/// <summary>
/// An in-app alert for one staff member about one job. The app checks for unread alerts when it opens and
/// every minute while it is open. A new alert is also pushed to the member's registered Android phones
/// (Stage 3, S3-05): `PushPending` is written with the alert, so only a committed alert is ever pushed, and the
/// push dispatcher clears it once it has planned the pushes. The push carries only the alert and binding IDs.
/// </summary>
public sealed class StaffAlert
{
    private StaffAlert()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public Guid MemberId { get; private set; }
    public StaffAlertKind Kind { get; private set; }
    public int? ApprovedCount { get; private set; }
    public int? DeclinedCount { get; private set; }
    public string? CustomerComment { get; private set; }
    public int? EstimateVersion { get; private set; }
    public Guid? RequestId { get; private set; }
    public Guid? ApprovalId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }

    /// <summary>True until the push dispatcher has planned this alert's pushes (set on every new alert).</summary>
    public bool PushPending { get; private set; }

    public static StaffAlert Create(
        Guid workshopId,
        Guid jobId,
        Guid memberId,
        StaffAlertKind kind,
        StaffAlertDetails details,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new StaffAlert
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            JobId = jobId,
            MemberId = memberId,
            Kind = kind,
            ApprovedCount = details.ApprovedCount,
            DeclinedCount = details.DeclinedCount,
            CustomerComment = details.CustomerComment,
            EstimateVersion = details.EstimateVersion,
            RequestId = details.RequestId,
            ApprovalId = details.ApprovalId,
            CreatedAt = now,
            PushPending = true,
        };
    }

    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;

    /// <summary>The dispatcher has recorded one push per binding of the member (or decided none is due).</summary>
    public void MarkPushPlanned() => PushPending = false;
}
