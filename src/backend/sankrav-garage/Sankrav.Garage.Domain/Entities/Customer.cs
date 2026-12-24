using ErrorOr;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// A workshop customer. Two customers may share a phone number; the app never merges them.
/// </summary>
public sealed class Customer
{
    public const int NameMaxLength = 160;
    public const int PhoneMaxLength = 32;
    public const int EmailMaxLength = 254;
    public const int NoticeMaxLength = 128;

    private Customer()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Phone { get; private set; } = string.Empty;
    public string PhoneNormalized { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Whether the customer agrees to WhatsApp messages, as staff saved it. Null when nobody asked. An answer has no
    /// time limit and belongs to the number it was given for.
    /// </summary>
    public bool? MessagesAllowed { get; private set; }

    /// <summary>Names this one answer towards Sankrav Messages. Every new answer gets its own.</summary>
    public Guid? MessagesAnswerId { get; private set; }
    public DateTimeOffset? MessagesAnsweredAt { get; private set; }
    public Guid? MessagesAnsweredBy { get; private set; }

    /// <summary>The version of the consent wording the answer was given for. Null when Messages was not connected.</summary>
    public string? MessagesNotice { get; private set; }

    public static ErrorOr<Customer> Create(
        Guid workshopId,
        string name,
        string phone,
        DateTimeOffset now,
        string? email = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(phone);
        var normalizedEmail = ContactNormalization.NormalizeOptionalEmail(email);
        var validation = Validate(name, phone, normalizedEmail);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        return new Customer
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            Name = name.Trim(),
            Phone = ContactNormalization.FormatPhone(phone),
            PhoneNormalized = ContactNormalization.NormalizePhone(ContactNormalization.FormatPhone(phone)),
            Email = normalizedEmail,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public ErrorOr<Success> Update(
        string name,
        string phone,
        DateTimeOffset now,
        string? email = null,
        bool updateEmail = true)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(phone);
        var normalizedEmail = updateEmail ? ContactNormalization.NormalizeOptionalEmail(email) : Email;
        var validation = Validate(name, phone, normalizedEmail);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        // Agreeing for one number says nothing about another. A refusal stays: it is about the person.
        if (MessagesAllowed == true && !ContactNormalization.IsSameNumber(Phone, phone))
        {
            (MessagesAllowed, MessagesAnswerId, MessagesAnsweredAt) = (null, null, null);
            (MessagesAnsweredBy, MessagesNotice) = (null, null);
        }

        Name = name.Trim();
        Phone = ContactNormalization.FormatPhone(phone);
        PhoneNormalized = ContactNormalization.NormalizePhone(Phone);
        if (updateEmail)
        {
            Email = normalizedEmail;
        }

        UpdatedAt = now;
        return Result.Success;
    }

    public ErrorOr<bool> UpdateEmail(string? email, DateTimeOffset now)
    {
        var normalizedEmail = ContactNormalization.NormalizeOptionalEmail(email);
        if (normalizedEmail is not null && !ContactNormalization.IsValidEmail(normalizedEmail))
        {
            return GarageErrors.Customer.InvalidEmail;
        }

        if (string.Equals(Email, normalizedEmail, StringComparison.Ordinal))
        {
            return false;
        }

        Email = normalizedEmail;
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// Saves what staff recorded. Null, or the answer already saved for this wording, changes nothing. The same answer
    /// saved again under a new wording is a new answer.
    /// </summary>
    public void AnswerMessages(bool? allowed, string? notice, Guid memberId, DateTimeOffset now)
    {
        if (allowed is null || (allowed == MessagesAllowed && (notice is null || notice == MessagesNotice)))
        {
            return;
        }

        MessagesAllowed = allowed;
        MessagesAnswerId = Guid.NewGuid();
        MessagesAnsweredAt = now;
        MessagesAnsweredBy = memberId;
        MessagesNotice = notice;
        UpdatedAt = now;
    }

    private static ErrorOr<Success> Validate(string? name, string? phone, string? normalizedEmail)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameMaxLength)
        {
            return GarageErrors.Customer.InvalidName;
        }

        if (string.IsNullOrWhiteSpace(phone) || phone.Trim().Length > PhoneMaxLength
            || ContactNormalization.NormalizePhone(phone).Length == 0)
        {
            return GarageErrors.Customer.InvalidPhone;
        }

        if (normalizedEmail is not null && !ContactNormalization.IsValidEmail(normalizedEmail))
        {
            return GarageErrors.Customer.InvalidEmail;
        }

        return Result.Success;
    }
}
