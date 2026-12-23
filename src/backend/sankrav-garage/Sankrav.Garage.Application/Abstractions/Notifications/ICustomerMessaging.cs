namespace Sankrav.Garage.Application.Abstractions.Notifications;

/// <summary>What happened when a customer message was handed to Sankrav Messages.</summary>
public enum CustomerMessageOutcome
{
    /// <summary>Messages holds it. This is not proof of delivery: read the status for that.</summary>
    Queued = 1,

    /// <summary>Not confirmed. Retry with the same message ID and content until it expires.</summary>
    Unavailable = 2,

    /// <summary>The message itself is wrong; sending it again will not help.</summary>
    Rejected = 3,

    /// <summary>Messaging is switched off here.</summary>
    Disabled = 4,
}

/// <summary>A value for one template field: its name, or its position ("1") when the template is not named.</summary>
public sealed record MessageField(string Name, string Value)
{
    // Values are customer data: never print them.
    public override string ToString() => nameof(MessageField);
}

public sealed record MessageButton(int Index, string Type, string Value)
{
    public override string ToString() => nameof(MessageButton);
}

/// <summary>One WhatsApp message built from an approved template.</summary>
public sealed record CustomerMessage
{
    /// <summary>Unique across Garage and kept for every retry. Reusing it with other content is a conflict.</summary>
    public required Guid MessageId { get; init; }

    /// <summary>E.164, such as +919876543210.</summary>
    public required string PhoneNumber { get; init; }

    /// <summary>Points to the customer's recorded consent for this purpose. Not personal data.</summary>
    public required string ConsentReference { get; init; }

    /// <summary>Points to the Garage record behind the message, such as a job ID. Not personal data.</summary>
    public required string TransactionReference { get; init; }

    public required string TemplateKey { get; init; }

    public required string Locale { get; init; }

    public required int Revision { get; init; }

    public required string Category { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }

    /// <summary>At most 24 hours after <see cref="RequestedAt"/>.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    public IReadOnlyList<MessageField> Header { get; init; } = [];

    public IReadOnlyList<MessageField> Body { get; init; } = [];

    public IReadOnlyList<MessageButton> Buttons { get; init; } = [];

    public override string ToString() => nameof(CustomerMessage);
}

public sealed record MessageTemplateField(string Name, string Type, int Limit);

public sealed record MessageTemplateButton(int Index, string Type, string? Prefix, int Limit);

/// <summary>A template revision Messages has published to Garage.</summary>
public sealed record MessageTemplate(string Key, string Locale, string Variant, int Number, string Category)
{
    public bool Named { get; init; }

    public IReadOnlyList<MessageTemplateField> Header { get; init; } = [];

    public IReadOnlyList<MessageTemplateField> Body { get; init; } = [];

    public IReadOnlyList<MessageTemplateButton> Buttons { get; init; } = [];
}

/// <summary>Where a message stands. A higher version replaces a lower one; versions may skip.</summary>
public sealed record MessageDeliveryStatus(string State, string? Reason, long Version, bool Conflict)
{
    public DateTimeOffset? NextEligibleAt { get; init; }
}

/// <summary>
/// WhatsApp messages to customers through Sankrav Messages. The caller decides whether a message may be sent: the
/// workshop, the customer, their consent and the template. Reads throw <see cref="HttpRequestException"/> or a
/// cancellation when Messages cannot answer.
/// </summary>
public interface ICustomerMessaging
{
    bool IsEnabled { get; }

    Task<CustomerMessageOutcome> SendAsync(CustomerMessage message, CancellationToken cancellationToken);

    /// <summary>Asks Messages. Flows read the saved copy from <see cref="IMessageTemplateCatalog"/> instead.</summary>
    Task<IReadOnlyList<MessageTemplate>> GetTemplatesAsync(CancellationToken cancellationToken);

    /// <summary>Null when Messages does not know the ID, which is also normal just after sending.</summary>
    Task<MessageDeliveryStatus?> GetStatusAsync(Guid messageId, CancellationToken cancellationToken);
}
