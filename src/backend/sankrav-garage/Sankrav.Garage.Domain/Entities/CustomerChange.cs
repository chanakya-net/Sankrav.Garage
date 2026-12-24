using Sankrav.Garage.Domain.Common;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// A recorded change to a saved customer's details: who, when, which field, and the old and new values masked.
/// Approval requests use this to flag an answer when the sender changed the email or phone it went to.
/// </summary>
public sealed class CustomerChange
{
    public const string NameField = "name";
    public const string PhoneField = "phone";
    public const string EmailField = "email";
    public const string MessagesField = "messages";
    public const string VehicleMovedInField = "vehicleMovedIn";
    public const string VehicleMovedOutField = "vehicleMovedOut";

    private CustomerChange()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid CustomerId { get; private set; }
    public string Field { get; private set; } = string.Empty;
    public string? FromMasked { get; private set; }
    public string? ToMasked { get; private set; }
    public Guid MemberId { get; private set; }
    public DateTimeOffset At { get; private set; }

    public static CustomerChange Record(Customer customer, string field, string? from, string? to, Guid memberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return new CustomerChange
        {
            Id = Guid.NewGuid(),
            WorkshopId = customer.WorkshopId,
            CustomerId = customer.Id,
            Field = field,
            FromMasked = Mask(field, from),
            ToMasked = Mask(field, to),
            MemberId = memberId,
            At = now,
        };
    }

    /// <summary>Changes between two snapshots of a customer, masked. Empty when nothing changed.</summary>
    public static List<CustomerChange> Diff(
        Customer customer,
        (string Name, string Phone, string? Email) before,
        Guid memberId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(customer);
        var changes = new List<CustomerChange>();
        if (!string.Equals(before.Name, customer.Name, StringComparison.Ordinal))
        {
            changes.Add(Record(customer, NameField, before.Name, customer.Name, memberId, now));
        }

        // +91 added to a number saved without it is the same number: nobody changed the contact.
        if (!ContactNormalization.IsSameNumber(before.Phone, customer.Phone))
        {
            changes.Add(Record(customer, PhoneField, before.Phone, customer.Phone, memberId, now));
        }

        if (!string.Equals(before.Email, customer.Email, StringComparison.Ordinal))
        {
            changes.Add(Record(customer, EmailField, before.Email, customer.Email, memberId, now));
        }

        return changes;
    }

    /// <summary>The change of the WhatsApp answer, or null when it is the same.</summary>
    public static CustomerChange? MessagesAnswer(Customer customer, bool? before, Guid memberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return before == customer.MessagesAllowed
            ? null
            : Record(customer, MessagesField, YesNo(before), YesNo(customer.MessagesAllowed), memberId, now);
    }

    private static string? YesNo(bool? answer) =>
        answer switch
        {
            true => "yes",
            false => "no",
            _ => null,
        };

    public static string? Mask(string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return field switch
        {
            EmailField => ContactNormalization.MaskEmail(trimmed),
            PhoneField => MaskPhone(trimmed),
            NameField => $"{trimmed[0]}•••",
            _ => trimmed.Length <= 24 ? trimmed : trimmed[..24],
        };
    }

    private static string MaskPhone(string phone)
    {
        var digits = ContactNormalization.NormalizePhone(phone);
        return digits.Length <= 2 ? "•••" : $"•••{digits[^2..]}";
    }
}
