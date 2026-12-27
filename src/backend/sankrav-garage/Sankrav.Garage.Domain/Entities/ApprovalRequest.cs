using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Entities;

public sealed record ApprovalRequestCreateInput(
    Guid Id,
    Guid WorkshopId,
    Guid JobId,
    Guid DocumentId,
    string TokenHash,
    string RecipientEmail,
    string IdentityCheckHash,
    Guid SentBy,
    int LinkDays,
    string Language,
    long EstimatedTotalPaise,
    bool SenderChangedContact)
{
    /// <summary>Set when the link goes by WhatsApp. The email, if there is one, is then only the fallback.</summary>
    public string? MessagePhone { get; init; }
}

public sealed record ApprovalResendInput(
    string TokenHash,
    string IdentityCheckHash,
    string RecipientEmail,
    int LinkDays,
    bool SenderChangedContact)
{
    public string? MessagePhone { get; init; }
}

/// <summary>
/// A request for the customer to approve an estimate version, sent by WhatsApp or email. Only the token's hash is stored; the link
/// itself goes only to the customer. The identity check (job card number and last 6 phone digits) is stored as one
/// keyed hash made when the request is sent. One open request per job: sending a newer version replaces it.
/// </summary>
public sealed class ApprovalRequest
{
    public const int MaxIdentityFailures = 5;
    public const int MinLinkDays = 1;
    public const int MaxLinkDays = 14;
    public const int DefaultLinkDays = 3;

    private ApprovalRequest()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public Guid DocumentId { get; private set; }
    public string? TokenHash { get; private set; }

    /// <summary>
    /// Empty when the customer has no email address and the link went by WhatsApp. Not null, because the version of
    /// Garage before this one requires a value and must still run after a rollback.
    /// </summary>
    public string RecipientEmail { get; private set; } = string.Empty;

    /// <summary>Where the link went, masked: an email address, or a phone number when it went by WhatsApp.</summary>
    public string RecipientEmailMasked { get; private set; } = string.Empty;

    public bool IsSentByMessage => !RecipientEmailMasked.Contains('@', StringComparison.Ordinal);
    public string IdentityCheckHash { get; private set; } = string.Empty;
    public ApprovalRequestStatus Status { get; private set; }
    public DocumentCodeEmailStatus EmailStatus { get; private set; }
    public DateTimeOffset EmailQueuedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? FirstOpenedAt { get; private set; }
    public int FailedIdentityChecks { get; private set; }
    public DateTimeOffset? LockedAt { get; private set; }
    public Guid SentBy { get; private set; }
    public DateTimeOffset SentAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public string Language { get; private set; } = string.Empty;
    public long EstimatedTotalPaise { get; private set; }
    public bool SenderChangedContact { get; private set; }

    public bool IsWaiting => Status is ApprovalRequestStatus.Sent or ApprovalRequestStatus.Opened;

    public bool IsAnswered =>
        Status is ApprovalRequestStatus.Approved or ApprovalRequestStatus.Declined or ApprovalRequestStatus.PartlyApproved;

    public static ApprovalRequest Create(ApprovalRequestCreateInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new ApprovalRequest
        {
            Id = input.Id,
            WorkshopId = input.WorkshopId,
            JobId = input.JobId,
            DocumentId = input.DocumentId,
            TokenHash = input.TokenHash,
            RecipientEmail = input.RecipientEmail,
            RecipientEmailMasked = Mask(input.MessagePhone, input.RecipientEmail),
            IdentityCheckHash = input.IdentityCheckHash,
            Status = ApprovalRequestStatus.Sent,
            EmailStatus = DocumentCodeEmailStatus.Queued,
            EmailQueuedAt = now,
            ExpiresAt = now.AddDays(Math.Clamp(input.LinkDays, MinLinkDays, MaxLinkDays)),
            SentBy = input.SentBy,
            SentAt = now,
            Language = input.Language,
            EstimatedTotalPaise = input.EstimatedTotalPaise,
            SenderChangedContact = input.SenderChangedContact,
        };
    }

    /// <summary>Open for the customer: waiting for an answer, not locked and not past its end.</summary>
    public bool IsOpen(DateTimeOffset now) => IsWaiting && LockedAt is null && ExpiresAt > now;

    /// <summary>
    /// True the first time the identity check passes on a waiting request. A passed check on an answered or replaced
    /// request (to see its answers or the "replaced" note) resets the failure count but never changes its status.
    /// </summary>
    public bool RecordOpened(DateTimeOffset now)
    {
        FailedIdentityChecks = 0;
        if (FirstOpenedAt is not null || !IsWaiting)
        {
            return false;
        }

        FirstOpenedAt = now;
        Status = ApprovalRequestStatus.Opened;
        return true;
    }

    /// <summary>
    /// Counts a failed identity check. Returns true when this failure locks the link. A waiting request becomes
    /// Locked; an answered or replaced one keeps its status and only stops accepting identity checks.
    /// </summary>
    public bool RecordFailedIdentityCheck(DateTimeOffset now)
    {
        FailedIdentityChecks++;
        if (FailedIdentityChecks < MaxIdentityFailures)
        {
            return false;
        }

        LockedAt = now;
        if (IsWaiting)
        {
            Status = ApprovalRequestStatus.Locked;
            EndedAt = now;
        }

        return true;
    }

    public void Answer(ApprovalDecision decision, DateTimeOffset now)
    {
        Status = decision switch
        {
            ApprovalDecision.Approved => ApprovalRequestStatus.Approved,
            ApprovalDecision.Declined => ApprovalRequestStatus.Declined,
            _ => ApprovalRequestStatus.PartlyApproved,
        };
        EndedAt = now;
    }

    /// <summary>Ends a waiting request as replaced, cancelled or expired. Answered requests keep their answer.</summary>
    public bool End(ApprovalRequestStatus status, DateTimeOffset now)
    {
        if (!IsWaiting && Status != ApprovalRequestStatus.Locked)
        {
            return false;
        }

        Status = status;
        EndedAt ??= now;
        return true;
    }

    /// <summary>
    /// A new link for the same version, to the customer's current number or email. The old link stops working and the
    /// failed-check count resets. A contact-change flag is never cleared by a resend, only added.
    /// </summary>
    public void Resend(ApprovalResendInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        TokenHash = input.TokenHash;
        IdentityCheckHash = input.IdentityCheckHash;
        RecipientEmail = input.RecipientEmail;
        RecipientEmailMasked = Mask(input.MessagePhone, input.RecipientEmail);
        SenderChangedContact = SenderChangedContact || input.SenderChangedContact;
        var linkDays = input.LinkDays;
        FailedIdentityChecks = 0;
        LockedAt = null;
        EndedAt = null;
        Status = FirstOpenedAt is null ? ApprovalRequestStatus.Sent : ApprovalRequestStatus.Opened;
        EmailStatus = DocumentCodeEmailStatus.Queued;
        EmailQueuedAt = now;
        ExpiresAt = now.AddDays(Math.Clamp(linkDays, MinLinkDays, MaxLinkDays));
    }

    /// <summary>
    /// WhatsApp did not take the link: the same link goes to the email address. False when there is none, or when the
    /// request was resent or ended since.
    /// </summary>
    public bool FallBackToEmail(string expectedTokenHash, DateTimeOffset now)
    {
        if (!IsWaiting || RecipientEmail.Length == 0 || !IsSentByMessage
            || !string.Equals(TokenHash, expectedTokenHash, StringComparison.Ordinal))
        {
            return false;
        }

        RecipientEmailMasked = ContactNormalization.MaskEmail(RecipientEmail);
        EmailStatus = DocumentCodeEmailStatus.Queued;
        EmailQueuedAt = now;
        return true;
    }

    private static string Mask(string? messagePhone, string email) =>
        messagePhone is null ? ContactNormalization.MaskEmail(email) : ContactNormalization.MaskPhone(messagePhone);

    public bool CanResend => IsWaiting || Status is ApprovalRequestStatus.Locked or ApprovalRequestStatus.Expired;

    /// <summary>
    /// Records what the mail worker reported. A success always shows as sent (a late success after the stale-email
    /// sweep marked it failed is still true news). A failure only changes a queued email, so a late failure after the
    /// sweep already failed it never repeats the history entry and alert. WhatsApp can also report a failure after it
    /// took the message. True when a failure was newly recorded.
    /// </summary>
    public bool RecordEmailResult(bool succeeded)
    {
        if (succeeded)
        {
            EmailStatus = DocumentCodeEmailStatus.Sent;
            return false;
        }

        var isNews = EmailStatus == DocumentCodeEmailStatus.Queued
            || (EmailStatus == DocumentCodeEmailStatus.Sent && IsSentByMessage);
        if (!isNews)
        {
            return false;
        }

        EmailStatus = DocumentCodeEmailStatus.Failed;

        // Nobody needs an alert about a request that was cancelled or answered.
        return IsWaiting;
    }

    /// <summary>
    /// A waiting request whose email has sat in "queued" since before the cutoff (the process died before the send
    /// finished) is marked failed, so staff see it and resend. True when it changed.
    /// </summary>
    public bool MarkStaleQueuedEmailFailed(DateTimeOffset staleBefore)
    {
        if (!IsWaiting || EmailStatus != DocumentCodeEmailStatus.Queued || EmailQueuedAt > staleBefore)
        {
            return false;
        }

        EmailStatus = DocumentCodeEmailStatus.Failed;
        return true;
    }
}

/// <summary>A 30-minute viewing session started by a passed identity check. Only its hash is stored.</summary>
public sealed class ApprovalViewSession
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private ApprovalViewSession()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid RequestId { get; private set; }
    public string SessionHash { get; private set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static ApprovalViewSession Create(Guid workshopId, Guid requestId, string sessionHash, DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            RequestId = requestId,
            SessionHash = sessionHash,
            ExpiresAt = now + Lifetime,
            CreatedAt = now,
        };
}
