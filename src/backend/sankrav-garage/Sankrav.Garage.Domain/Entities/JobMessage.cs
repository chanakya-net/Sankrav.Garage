using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>A filled-in template field.</summary>
public sealed record JobMessageField(string Name, string Value)
{
    // Values are customer data: never print them.
    public override string ToString() => nameof(JobMessageField);
}

/// <summary>The approved template revision and its values, frozen when the message is saved.</summary>
public sealed record JobMessageContent(string TemplateKey, string Locale, int Revision, string Category)
{
    public IReadOnlyList<JobMessageField> Body { get; init; } = [];
}

public sealed record JobMessageInput(
    Guid Id,
    Guid WorkshopId,
    Guid JobId,
    JobMessageKind Kind,
    string RecipientPhone,
    JobMessageContent Content,
    Guid RequestedBy)
{
    /// <summary>The customer's answer this message relies on.</summary>
    public required JobMessageConsent Consent { get; init; }

    /// <summary>How long the message waits, so staff can still stop it.</summary>
    public TimeSpan Wait { get; init; }

    /// <summary>For a delayed job: the later day it tells.</summary>
    public DateOnly? HandoverDate { get; init; }
}

/// <summary>The customer's saved Yes: which answer it was and when staff saved it.</summary>
public sealed record JobMessageConsent(Guid AnswerId, DateTimeOffset AnsweredAt, string? Notice);

/// <summary>
/// One WhatsApp message to the customer of a job. It is saved in the transaction of the change it tells about, or of
/// the request when staff send it themselves, and sent afterwards.
/// The content never changes, so every retry repeats the same message under the same dispatch ID and Messages
/// delivers it once.
/// </summary>
public sealed class JobMessage
{
    public const int PhoneMaxLength = 16;
    public const int TemplateTextMaxLength = 128;
    public const int OutcomeMaxLength = 64;

    /// <summary>The outcome of a stopped message that a later change to the job made out of date.</summary>
    public const string Replaced = "Replaced";

    /// <summary>The outcome of a message that staff stopped.</summary>
    public const string StoppedByStaff = "StoppedByStaff";

    /// <summary>A message about a vehicle just received is old news after this. Messages allows at most 24 hours.</summary>
    public static readonly TimeSpan SendWindow = TimeSpan.FromHours(6);

    /// <summary>How long after the send window the delivery status is still read.</summary>
    public static readonly TimeSpan StatusWindow = TimeSpan.FromHours(24);

    /// <summary>A claim not recorded by then was lost in a crash; the message is due again.</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(5);

    /// <summary>The pause before trying again when nothing was handed over yet.</summary>
    private static readonly TimeSpan HoldBackDelay = TimeSpan.FromMinutes(1);

    private static readonly int[] DelaySeconds = [5, 15, 30, 60, 120, 300, 900, 1800, 3600];

    private JobMessage()
    {
    }

    /// <summary>Made by the browser or phone when staff send it, so a repeated request finds the first one.</summary>
    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }

    /// <summary>The ID Messages knows. Made here, so no client can choose one that another workshop uses.</summary>
    public Guid DispatchId { get; private set; }
    public JobMessageKind Kind { get; private set; }
    public JobMessageStatus Status { get; private set; }
    public string RecipientPhone { get; private set; } = string.Empty;
    public string TemplateKey { get; private set; } = string.Empty;
    public string Locale { get; private set; } = string.Empty;
    public int Revision { get; private set; }
    public string Category { get; private set; } = string.Empty;
    public IReadOnlyList<JobMessageField> Body { get; private set; } = [];
    public Guid RequestedBy { get; private set; }

    /// <summary>The customer's answer this message relies on. Null only for messages saved before Garage asked.</summary>
    public Guid? ConsentAnswerId { get; private set; }
    public DateTimeOffset? ConsentAnsweredAt { get; private set; }
    public string? ConsentNotice { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>When to send or to read the status next. Null when nothing is left to do.</summary>
    public DateTimeOffset? NextActionAt { get; private set; }

    /// <summary>Counts every claim and never goes down while the message waits: a late result is recognised by it.</summary>
    public int Attempts { get; private set; }

    /// <summary>How many of the claims ended before the message was handed over.</summary>
    public int HeldBack { get; private set; }

    /// <summary>
    /// An earlier attempt was claimed and never confirmed, so Messages may hold the message. Read it on a claimed
    /// message that is still waiting: the claim itself is the first attempt.
    /// </summary>
    public bool MayHaveLeft => Attempts - HeldBack > 1;
    public long DeliveryVersion { get; private set; }

    /// <summary>Why it failed or was stopped, as a short code. Never provider text.</summary>
    public string? Outcome { get; private set; }

    /// <summary>For a delayed job: the later day this message tells the customer.</summary>
    public DateOnly? HandoverDate { get; private set; }

    /// <summary>It is certain that the message has not left Garage: every claim ended before it was handed over.</summary>
    public bool IsUnsent => Status == JobMessageStatus.Waiting && Attempts == HeldBack;

    public static JobMessage Create(JobMessageInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new JobMessage
        {
            Id = input.Id,
            WorkshopId = input.WorkshopId,
            JobId = input.JobId,
            DispatchId = Guid.NewGuid(),
            Kind = input.Kind,
            Status = JobMessageStatus.Waiting,
            RecipientPhone = input.RecipientPhone,
            TemplateKey = input.Content.TemplateKey,
            Locale = input.Content.Locale,
            Revision = input.Content.Revision,
            Category = input.Content.Category,
            Body = input.Content.Body,
            RequestedBy = input.RequestedBy,
            ConsentAnswerId = input.Consent.AnswerId,
            ConsentAnsweredAt = input.Consent.AnsweredAt,
            ConsentNotice = input.Consent.Notice,
            RequestedAt = now,
            ExpiresAt = now + input.Wait + SendWindow,
            UpdatedAt = now,
            NextActionAt = now + input.Wait,
            HandoverDate = input.HandoverDate,
        };
    }

    public void Claim(DateTimeOffset now)
    {
        Attempts++;
        NextActionAt = now + ClaimLease;
    }

    /// <summary>Messages could not be reached. The message or its status is tried again later.</summary>
    public void RetryLater(DateTimeOffset now) => Schedule(now);

    /// <summary>
    /// The question about the status got no answer. Asked again however old the message is: an outage must not hide
    /// that it failed.
    /// </summary>
    public void AskAgainLater(DateTimeOffset now) => NextActionAt = now + NextDelay();

    /// <summary>
    /// This attempt stopped before the message was handed over, so it does not count as one that may have left. Also for
    /// a known result that could not be saved yet: it is due again even when the status is no longer followed.
    /// </summary>
    public void HoldBack(DateTimeOffset now)
    {
        HeldBack++;
        NextActionAt = now + HoldBackDelay;
    }

    public void MarkQueued(DateTimeOffset now)
    {
        if (Status != JobMessageStatus.Waiting)
        {
            return;
        }

        Status = JobMessageStatus.Queued;
        UpdatedAt = now;
        (Attempts, HeldBack) = (0, 0);
        Schedule(now);
    }

    /// <summary>
    /// The send window closed, or the message was refused, after an attempt whose result was lost. Messages may have
    /// it, so only its status is followed from here on and staff cannot send another.
    /// </summary>
    public void LeaveUnconfirmed(DateTimeOffset now) => MoveTo(JobMessageStatus.Unconfirmed, now);

    /// <summary>
    /// Applies what Messages reported. An older version is ignored. A null status is no news, but its version counts,
    /// so an older answer arriving later is still ignored. A message that arrived can only become read.
    /// </summary>
    public void ApplyDelivery(JobMessageStatus? status, string? reason, long version, DateTimeOffset now)
    {
        var isNews = version > DeliveryVersion;
        DeliveryVersion = Math.Max(version, DeliveryVersion);
        if (!isNews || status is not { } reported || reported == Status
            || (Status == JobMessageStatus.Delivered && reported != JobMessageStatus.Read))
        {
            Schedule(now);
        }
        else if (reported == JobMessageStatus.Failed)
        {
            Fail(reason ?? "NotDelivered", now);
        }
        else
        {
            MoveTo(reported, now);
        }
    }

    public void Fail(string outcome, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        Status = JobMessageStatus.Failed;
        Outcome = outcome.Length > OutcomeMaxLength ? outcome[..OutcomeMaxLength] : outcome;
        UpdatedAt = now;
        NextActionAt = null;
    }

    public bool IsStoppedByStaff => Status == JobMessageStatus.Failed && Outcome == StoppedByStaff;

    /// <summary>False when the message has left, or may have.</summary>
    public bool Stop(string outcome, DateTimeOffset now)
    {
        if (!IsUnsent)
        {
            return false;
        }

        Fail(outcome, now);
        return true;
    }

    private void MoveTo(JobMessageStatus status, DateTimeOffset now)
    {
        Status = status;
        UpdatedAt = now;
        Schedule(now);
    }

    private void Schedule(DateTimeOffset now)
    {
        var finished = Status is JobMessageStatus.Read or JobMessageStatus.Failed
            || now >= ExpiresAt + StatusWindow;
        NextActionAt = finished
            ? null
            : now + NextDelay();
    }

    private TimeSpan NextDelay() =>
        TimeSpan.FromSeconds(DelaySeconds[Math.Clamp(Attempts - HeldBack - 1, 0, DelaySeconds.Length - 1)]);
}
