namespace Sankrav.Garage.Application.Features.Customers.Contracts;

public sealed record VehicleDto(
    Guid Id,
    Guid CustomerId,
    string RegistrationNumber,
    string? MakeModel,
    int? LastOdometerKm,
    string? FuelType = null);

public sealed record CustomerDto(
    Guid Id,
    string Name,
    string Phone,
    string? Email,
    DateTimeOffset CreatedAt,
    IReadOnlyList<VehicleDto> Vehicles)
{
    /// <summary>Whether the customer agrees to WhatsApp messages. Null when nobody asked.</summary>
    public bool? MessagesAllowed { get; init; }
}
