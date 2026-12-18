using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// The ledger row for one push of one alert to one binding. Its key (workshop, alert, binding) is what makes a push
/// happen at most once: the row is created once, and only a Pending row can be attempted.
/// </summary>
public sealed class PushDelivery
{
    public const int OutcomeMaxLength = 32;

    private PushDelivery()
    {
    }

    public Guid WorkshopId { get; private set; }
    public Guid AlertId { get; private set; }
    public Guid BindingId { get; private set; }
    public Guid MemberId { get; private set; }
    public PushDeliveryStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>Why it was suppressed or failed, as a short code (never provider text).</summary>
    public string? Outcome { get; private set; }

    public static PushDelivery Create(Guid workshopId, Guid alertId, Guid bindingId, Guid memberId, DateTimeOffset now) =>
        new()
        {
            WorkshopId = workshopId,
            AlertId = alertId,
            BindingId = bindingId,
            MemberId = memberId,
            Status = PushDeliveryStatus.Pending,
            NextAttemptAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };

    public bool IsDue(DateTimeOffset now) => Status == PushDeliveryStatus.Pending && NextAttemptAt <= now;

    /// <summary>Marks the attempt as started; committed before the push service is called.</summary>
    public void StartAttempt(DateTimeOffset now)
    {
        if (Status != PushDeliveryStatus.Pending)
        {
            throw new InvalidOperationException("Only a pending push can be attempted.");
        }

        Status = PushDeliveryStatus.Sending;
        Attempts++;
        UpdatedAt = now;
    }

    /// <summary>The attempt was claimed but the push service was never called (shutdown): it is due again.</summary>
    public void ReleaseUnattempted(DateTimeOffset now)
    {
        if (Status != PushDeliveryStatus.Sending)
        {
            return;
        }

        Status = PushDeliveryStatus.Pending;
        Attempts = Math.Max(0, Attempts - 1);
        UpdatedAt = now;
    }

    public void Suppress(string reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reason);
        End(PushDeliveryStatus.Suppressed, reason, now);
    }

    public void MarkSent(DateTimeOffset now)
    {
        Status = PushDeliveryStatus.Sent;
        SentAt = now;
        Outcome = null;
        UpdatedAt = now;
    }

    public void Fail(string reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reason);
        End(PushDeliveryStatus.Failed, reason, now);
    }

    /// <summary>A transient failure: tries again after the delay, or gives up once the attempts are used.</summary>
    public void RetryLater(int maxAttempts, TimeSpan delay, DateTimeOffset now)
    {
        if (Attempts >= maxAttempts)
        {
            End(PushDeliveryStatus.Failed, "RetriesExhausted", now);
            return;
        }

        Status = PushDeliveryStatus.Pending;
        Outcome = "Transient";
        NextAttemptAt = now + delay;
        UpdatedAt = now;
    }

    private void End(PushDeliveryStatus status, string reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reason);
        Status = status;
        Outcome = reason.Length > OutcomeMaxLength ? reason[..OutcomeMaxLength] : reason;
        UpdatedAt = now;
    }
}
