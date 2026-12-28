using ErrorOr;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

public sealed class Vehicle
{
    public const int RegistrationMaxLength = 32;
    public const int MakeModelMaxLength = 120;

    private Vehicle()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid CustomerId { get; private set; }
    public string RegistrationNumber { get; private set; } = string.Empty;
    public string RegistrationNormalized { get; private set; } = string.Empty;
    public string? MakeModel { get; private set; }
    public string? FuelType { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static ErrorOr<Vehicle> Create(
        Guid workshopId,
        Guid customerId,
        string registrationNumber,
        string? makeModel,
        DateTimeOffset now,
        string? fuelType = null)
    {
        var validation = Validate(registrationNumber, makeModel, fuelType);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        return new Vehicle
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            CustomerId = customerId,
            RegistrationNumber = ContactNormalization.FormatRegistration(registrationNumber),
            RegistrationNormalized = ContactNormalization.NormalizeRegistration(registrationNumber),
            MakeModel = ContactNormalization.TrimToNull(makeModel),
            FuelType = fuelType,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// Updates the vehicle. Changing the customer moves the vehicle to its new owner;
    /// earlier jobs keep the customer recorded at their intake.
    /// </summary>
    public ErrorOr<Success> Update(
        Guid customerId,
        string registrationNumber,
        string? makeModel,
        DateTimeOffset now,
        string? fuelType = null)
    {
        var validation = Validate(registrationNumber, makeModel, fuelType);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        CustomerId = customerId;
        RegistrationNumber = ContactNormalization.FormatRegistration(registrationNumber);
        RegistrationNormalized = ContactNormalization.NormalizeRegistration(registrationNumber);
        MakeModel = ContactNormalization.TrimToNull(makeModel);
        FuelType = fuelType ?? FuelType;
        UpdatedAt = now;
        return Result.Success;
    }

    public static bool IsValidFuelType(string? fuelType) =>
        fuelType is null or "petrol" or "diesel" or "electric" or "hybrid";

    private static ErrorOr<Success> Validate(string? registrationNumber, string? makeModel, string? fuelType)
    {
        if (string.IsNullOrWhiteSpace(registrationNumber)
            || ContactNormalization.FormatRegistration(registrationNumber).Length > RegistrationMaxLength
            || ContactNormalization.NormalizeRegistration(registrationNumber).Length == 0)
        {
            return GarageErrors.Vehicle.InvalidRegistration;
        }

        if (!IsValidFuelType(fuelType))
        {
            return Error.Validation("Validation.Failed", "Invalid fuel type.");
        }

        if (makeModel is not null && makeModel.Trim().Length > MakeModelMaxLength)
        {
            return GarageErrors.Vehicle.InvalidMakeModel;
        }

        return Result.Success;
    }
}
