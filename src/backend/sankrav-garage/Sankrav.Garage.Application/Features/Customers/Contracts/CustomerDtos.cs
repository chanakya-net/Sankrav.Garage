namespace Sankrav.Garage.Application.Features.Customers.Contracts;

public sealed record VehicleDto(
    Guid Id,
    Guid CustomerId,
    string RegistrationNumber,
    string? MakeModel,
    int? LastOdometerKm);

public sealed record CustomerDto(
    Guid Id,
    string Name,
    string Phone,
    DateTimeOffset CreatedAt,
    IReadOnlyList<VehicleDto> Vehicles);
