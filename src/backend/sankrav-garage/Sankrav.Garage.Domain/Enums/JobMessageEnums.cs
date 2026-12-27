namespace Sankrav.Garage.Domain.Enums;

/// <summary>What a WhatsApp message to the customer is about. Each kind has its own approved template.</summary>
public enum JobMessageKind
{
    JobReceived = 1,

    /// <summary>The expected handover moved to a later day. It may go again for each new later day.</summary>
    JobDelayed = 2,

    /// <summary>The work is complete, with its summary, so the vehicle can be collected.</summary>
    VehicleReady = 3,

    JobCancelled = 4,
}

public enum JobMessageStatus
{
    /// <summary>Saved with the job, not yet handed to Sankrav Messages.</summary>
    Waiting = 1,

    /// <summary>Sankrav Messages holds it. WhatsApp may not have it yet.</summary>
    Queued = 2,

    /// <summary>WhatsApp took it. This is not proof of delivery.</summary>
    Sent = 3,

    Delivered = 4,
    Read = 5,

    /// <summary>It was refused, blocked or not sent in time. Staff may send a new one.</summary>
    Failed = 6,

    /// <summary>
    /// It may have arrived, but there is no clear answer: a lost confirmation or conflicting reports. Staff cannot
    /// send another, because the customer could get it twice.
    /// </summary>
    Unconfirmed = 7,

    /// <summary>
    /// Shown for a message that staff stopped before it left. It is saved as Failed with its reason, so an older
    /// version of Garage can read the row.
    /// </summary>
    Stopped = 8,
}

/// <summary>Why the button cannot send a message now.</summary>
public enum JobMessageBlock
{
    /// <summary>Messaging is switched off in this environment.</summary>
    Off = 1,

    JobClosed = 2,

    /// <summary>The customer's number is not an Indian mobile number.</summary>
    PhoneNotIndian = 3,

    /// <summary>The template is not approved and published yet, or does not fit this job.</summary>
    TemplateUnavailable = 4,

    /// <summary>The same message already went to the same number.</summary>
    AlreadySent = 5,

    /// <summary>The customer does not want WhatsApp messages.</summary>
    ConsentDeclined = 6,

    /// <summary>Nobody saved whether the customer agrees to WhatsApp messages.</summary>
    ConsentMissing = 7,

    /// <summary>The job is not at the point this message tells about.</summary>
    NotNeeded = 8,
}
