using ErrorOr;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Application.Features.Customers.Abstractions;

public sealed record CustomerSearch(Guid WorkshopId, string Term, int Limit);

public sealed record CustomerUpdateInput(
    Guid WorkshopId,
    Guid CustomerId,
    string Name,
    string Phone,
    string? Email,
    DateTimeOffset Now,
    bool UpdateEmail = true,
    Guid? MemberId = null);

public sealed record VehicleInput(Guid CustomerId, string RegistrationNumber, string? MakeModel);

public sealed record VehicleUpdateInput(
    Guid WorkshopId,
    Guid VehicleId,
    VehicleInput Vehicle,
    DateTimeOffset Now,
    Guid? MemberId = null);

public interface ICustomerPersistence
{
    Task<IReadOnlyList<CustomerDto>> SearchAsync(CustomerSearch search, CancellationToken cancellationToken);

    Task<ErrorOr<CustomerDto>> GetCustomerAsync(Guid workshopId, Guid customerId, CancellationToken cancellationToken);

    Task<CustomerDto> CreateCustomerAsync(Customer customer, CancellationToken cancellationToken);

    Task<ErrorOr<CustomerDto>> UpdateCustomerAsync(CustomerUpdateInput input, CancellationToken cancellationToken);

    Task<ErrorOr<VehicleDto>> CreateVehicleAsync(
        Guid workshopId,
        VehicleInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<VehicleDto>> UpdateVehicleAsync(VehicleUpdateInput input, CancellationToken cancellationToken);
}
