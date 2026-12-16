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

    private Customer()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Phone { get; private set; } = string.Empty;
    public string PhoneNormalized { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static ErrorOr<Customer> Create(Guid workshopId, string name, string phone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(phone);
        var validation = Validate(name, phone);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        return new Customer
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            Name = name.Trim(),
            Phone = phone.Trim(),
            PhoneNormalized = ContactNormalization.NormalizePhone(phone),
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public ErrorOr<Success> Update(string name, string phone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(phone);
        var validation = Validate(name, phone);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        Name = name.Trim();
        Phone = phone.Trim();
        PhoneNormalized = ContactNormalization.NormalizePhone(phone);
        UpdatedAt = now;
        return Result.Success;
    }

    private static ErrorOr<Success> Validate(string? name, string? phone)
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

        return Result.Success;
    }
}
