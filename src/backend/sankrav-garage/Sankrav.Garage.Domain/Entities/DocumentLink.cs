using ErrorOr;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

public enum WrongCodeOutcome
{
    Wrong = 1,
    LockedForHour = 2,
    LockedUntilResend = 3,
}

public sealed record DocumentLinkCreateInput(
    Guid Id,
    Guid WorkshopId,
    Guid DocumentId,
    Guid JobId,
    string TokenHash,
    string? RecipientEmail,
    string AccessCodeHash,
    int ExpiresInDays,
    int? DeleteAfterDeliveryDays,
    Guid CreatedBy,
    DateTimeOffset Now,
    DateTimeOffset? JobDeliveredAt = null)
{
    /// <summary>Set when the access code goes to the customer's WhatsApp number. The email is then only a fallback.</summary>
    public string? MessagePhone { get; init; }
}

/// <summary>
/// A read-only share link for one frozen document version. Protected by a single reusable access code
/// sent by WhatsApp, or emailed to <see cref="RecipientEmail"/>. When the link ends, its token hash, code hash and email
/// are cleared while the row stays for job history.
/// </summary>
public sealed class DocumentLink
{
    public const int MinLifetimeDays = 1;
    public const int MaxLifetimeDays = 60;
    public const int HourlyLockThreshold = 10;
    public const int DailyLockThreshold = 30;

    /// <summary>A short code has only six digits, so few guesses are allowed before a new code is needed.</summary>
    public const int ShortCodeLockThreshold = 5;
    public static readonly TimeSpan HourlyLockDuration = TimeSpan.FromHours(1);
    public static readonly TimeSpan DailyWindowDuration = TimeSpan.FromHours(24);

    private DocumentLink()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid DocumentId { get; private set; }
    public Guid JobId { get; private set; }
    public string? TokenHash { get; private set; }
    public string? RecipientEmail { get; private set; }

    /// <summary>Where the code went, masked: an email address, or a phone number when it went by WhatsApp.</summary>
    public string RecipientEmailMasked { get; private set; } = string.Empty;
    public bool IsSentByMessage => !RecipientEmailMasked.Contains('@', StringComparison.Ordinal);
    public string? AccessCodeHash { get; private set; }
    public DateTimeOffset? CodeSentAt { get; private set; }
    public DateTimeOffset CodeQueuedAt { get; private set; }
    public DocumentCodeEmailStatus CodeEmailStatus { get; private set; }
    public DateTimeOffset? FirstOpenedAt { get; private set; }
    public int FailedAttempts { get; private set; }
    public int DailyFailedAttempts { get; private set; }
    public DateTimeOffset? DailyFailedWindowStart { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }
    public bool LockedUntilResend { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public int? DeleteAfterDeliveryDays { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public DocumentLinkEndReason? EndReason { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static ErrorOr<DocumentLink> Create(DocumentLinkCreateInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalizedEmail = ContactNormalization.NormalizeOptionalEmail(input.RecipientEmail);
        if (normalizedEmail is null ? input.MessagePhone is null : !ContactNormalization.IsValidEmail(normalizedEmail))
        {
            return GarageErrors.DocumentLink.EmailRequired;
        }

        if (input.ExpiresInDays is < MinLifetimeDays or > MaxLifetimeDays)
        {
            return GarageErrors.DocumentLink.InvalidLifetime;
        }

        if (input.DeleteAfterDeliveryDays is < MinLifetimeDays or > MaxLifetimeDays)
        {
            return GarageErrors.DocumentLink.InvalidDeliveryDays;
        }

        var expiresAt = input.Now.AddDays(input.ExpiresInDays);
        var endsAt = expiresAt;
        if (input.JobDeliveredAt is { } deliveredAt && input.DeleteAfterDeliveryDays is { } deliveryDays)
        {
            var deliveryEnd = deliveredAt.AddDays(deliveryDays);
            if (deliveryEnd < endsAt)
            {
                endsAt = deliveryEnd;
            }
        }

        return new DocumentLink
        {
            Id = input.Id == Guid.Empty ? Guid.NewGuid() : input.Id,
            WorkshopId = input.WorkshopId,
            DocumentId = input.DocumentId,
            JobId = input.JobId,
            TokenHash = input.TokenHash,
            RecipientEmail = normalizedEmail,
            RecipientEmailMasked = Mask(input.MessagePhone, normalizedEmail),
            AccessCodeHash = input.AccessCodeHash,
            CodeQueuedAt = input.Now,
            CodeEmailStatus = DocumentCodeEmailStatus.Queued,
            ExpiresAt = expiresAt,
            DeleteAfterDeliveryDays = input.DeleteAfterDeliveryDays,
            EndsAt = endsAt,
            CreatedBy = input.CreatedBy,
            CreatedAt = input.Now,
        };
    }

    public bool IsLive(DateTimeOffset now) =>
        EndedAt is null && RevokedAt is null && TokenHash is not null && AccessCodeHash is not null && EndsAt > now;

    public bool IsTemporarilyLocked(DateTimeOffset now) =>
        !LockedUntilResend && LockedUntil is { } until && until > now;

    public bool IsLocked(DateTimeOffset now) =>
        LockedUntilResend || IsTemporarilyLocked(now);

    public WrongCodeOutcome RecordWrongCode(DateTimeOffset now, bool isShortCode = false)
    {
        FailedAttempts++;
        if (isShortCode && FailedAttempts >= ShortCodeLockThreshold)
        {
            LockedUntilResend = true;
            LockedUntil = null;
            return WrongCodeOutcome.LockedUntilResend;
        }

        if (DailyFailedWindowStart is null || now - DailyFailedWindowStart.Value >= DailyWindowDuration)
        {
            DailyFailedWindowStart = now;
            DailyFailedAttempts = 1;
        }
        else
        {
            DailyFailedAttempts++;
        }

        if (DailyFailedAttempts >= DailyLockThreshold)
        {
            LockedUntilResend = true;
            LockedUntil = null;
            return WrongCodeOutcome.LockedUntilResend;
        }

        if (FailedAttempts >= HourlyLockThreshold && FailedAttempts % HourlyLockThreshold == 0)
        {
            LockedUntil = now.Add(HourlyLockDuration);
            return WrongCodeOutcome.LockedForHour;
        }

        return WrongCodeOutcome.Wrong;
    }

    /// <summary>
    /// Clears wrong-code lockouts on valid access code entry and returns <c>true</c> on the first open of this link.
    /// </summary>
    public bool RecordSuccessfulOpen(DateTimeOffset now)
    {
        FailedAttempts = 0;
        DailyFailedAttempts = 0;
        DailyFailedWindowStart = null;
        LockedUntil = null;
        LockedUntilResend = false;
        if (FirstOpenedAt is not null)
        {
            return false;
        }

        FirstOpenedAt = now;
        return true;
    }

    /// <summary>A new code, sent by WhatsApp when <paramref name="messagePhone"/> is set and otherwise by email.</summary>
    public ErrorOr<Success> ReplaceAccessCode(string newAccessCodeHash, DateTimeOffset now, string? messagePhone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newAccessCodeHash);
        if (!IsLive(now))
        {
            return GarageErrors.DocumentLink.NotActive;
        }

        if (RecipientEmail is null && messagePhone is null)
        {
            return GarageErrors.DocumentLink.EmailRequired;
        }

        AccessCodeHash = newAccessCodeHash;
        RecipientEmailMasked = Mask(messagePhone, RecipientEmail);
        FailedAttempts = 0;
        DailyFailedAttempts = 0;
        DailyFailedWindowStart = null;
        LockedUntil = null;
        LockedUntilResend = false;
        CodeEmailStatus = DocumentCodeEmailStatus.Queued;
        CodeQueuedAt = now;
        CodeSentAt = null;
        return Result.Success;
    }

    /// <summary>WhatsApp did not take the code: the same code goes to the email address. Wrong tries still count.</summary>
    public bool FallBackToEmail(string expectedAccessCodeHash, DateTimeOffset now)
    {
        if (EndedAt is not null || RecipientEmail is null || !IsSentByMessage
            || !string.Equals(AccessCodeHash, expectedAccessCodeHash, StringComparison.Ordinal))
        {
            return false;
        }

        RecipientEmailMasked = ContactNormalization.MaskEmail(RecipientEmail);
        CodeEmailStatus = DocumentCodeEmailStatus.Queued;
        CodeQueuedAt = now;
        return true;
    }

    public bool MarkCodeEmailSent(string expectedAccessCodeHash, DateTimeOffset now)
    {
        if (EndedAt is not null || !string.Equals(AccessCodeHash, expectedAccessCodeHash, StringComparison.Ordinal))
        {
            return false;
        }

        CodeEmailStatus = DocumentCodeEmailStatus.Sent;
        CodeSentAt = now;
        return true;
    }

    public bool MarkCodeEmailFailed(string expectedAccessCodeHash)
    {
        if (EndedAt is not null || !string.Equals(AccessCodeHash, expectedAccessCodeHash, StringComparison.Ordinal))
        {
            return false;
        }

        CodeEmailStatus = DocumentCodeEmailStatus.Failed;
        return true;
    }

    public bool MarkStaleQueuedEmailFailed(DateTimeOffset staleBefore)
    {
        if (EndedAt is not null
            || CodeEmailStatus != DocumentCodeEmailStatus.Queued
            || CodeQueuedAt > staleBefore)
        {
            return false;
        }

        CodeEmailStatus = DocumentCodeEmailStatus.Failed;
        return true;
    }

    /// <summary>
    /// Shortens <see cref="EndsAt"/> when the job is marked delivered. Never lengthens an existing end date.
    /// </summary>
    public bool ApplyJobDelivered(DateTimeOffset deliveredAt)
    {
        if (EndedAt is not null || RevokedAt is not null || DeleteAfterDeliveryDays is null)
        {
            return false;
        }

        var candidate = deliveredAt.AddDays(DeleteAfterDeliveryDays.Value);
        if (candidate >= EndsAt)
        {
            return false;
        }

        EndsAt = candidate;
        return true;
    }

    public bool Revoke(DateTimeOffset now)
    {
        if (EndedAt is not null)
        {
            return false;
        }

        RevokedAt = now;
        EndedAt = now;
        EndReason = DocumentLinkEndReason.Revoked;
        ClearSecrets();
        return true;
    }

    public DocumentLinkEndReason? EndByCleanup(DateTimeOffset now)
    {
        if (EndedAt is not null || EndsAt > now)
        {
            return null;
        }

        var reason = DeleteAfterDeliveryDays.HasValue && EndsAt < ExpiresAt
            ? DocumentLinkEndReason.Delivered
            : DocumentLinkEndReason.Expired;
        EndedAt = now;
        EndReason = reason;
        ClearSecrets();
        return reason;
    }

    private static string Mask(string? messagePhone, string? email) =>
        messagePhone is null ? ContactNormalization.MaskEmail(email!) : ContactNormalization.MaskPhone(messagePhone);

    private void ClearSecrets()
    {
        TokenHash = null;
        AccessCodeHash = null;
        RecipientEmail = null;
    }
}
