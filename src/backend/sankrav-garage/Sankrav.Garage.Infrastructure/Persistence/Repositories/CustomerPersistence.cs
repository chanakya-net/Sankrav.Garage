using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Customers.Abstractions;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

public sealed class CustomerPersistence(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts) : ICustomerPersistence
{
    private const int MinPhoneDigits = 3;
    private const int MinRegistrationChars = 2;

    public async Task<IReadOnlyList<CustomerDto>> SearchAsync(CustomerSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(search.WorkshopId, cancellationToken);

        var namePattern = WorkshopTransactions.ContainsPattern(search.Term);
        var digits = ContactNormalization.NormalizePhone(search.Term);
        var registration = ContactNormalization.NormalizeRegistration(search.Term);
        var matchPhone = digits.Length >= MinPhoneDigits;
        var matchRegistration = registration.Length >= MinRegistrationChars;

        var customers = await dbContext.Customers
            .AsNoTracking()
            .Where(c => c.WorkshopId == search.WorkshopId)
            .Where(c => EF.Functions.ILike(c.Name, namePattern, @"\")
                || (matchPhone && c.PhoneNormalized.Contains(digits))
                || (matchRegistration && dbContext.Vehicles.Any(v =>
                    v.WorkshopId == search.WorkshopId
                    && v.CustomerId == c.Id
                    && v.RegistrationNormalized.Contains(registration))))
            .OrderBy(c => c.Name)
            .ThenBy(c => c.CreatedAt)
            .Take(search.Limit)
            .ToListAsync(cancellationToken);

        var vehicles = await LoadVehiclesAsync(search.WorkshopId, customers.Select(c => c.Id).ToArray(), cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return customers.Select(c => ToDto(c, vehicles)).ToArray();
    }

    public async Task<CustomerDto> CreateCustomerAsync(Customer customer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customer);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(customer.WorkshopId, cancellationToken);
        dbContext.Customers.Add(customer);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToDto(customer, []);
    }

    public async Task<ErrorOr<CustomerDto>> UpdateCustomerAsync(CustomerUpdateInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(input.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var customer = await dbContext.Customers
            .Where(c => c.WorkshopId == input.WorkshopId && c.Id == input.CustomerId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (customer is null)
        {
            return GarageErrors.Customer.NotFound;
        }

        var updated = customer.Update(input.Name, input.Phone, input.Now, input.Email, input.UpdateEmail);
        if (updated.IsError)
        {
            return updated.Errors;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        var vehicles = await LoadVehiclesAsync(input.WorkshopId, [customer.Id], cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToDto(customer, vehicles);
    }

    public async Task<ErrorOr<VehicleDto>> CreateVehicleAsync(
        Guid workshopId,
        VehicleInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        if (!await CustomerExistsAsync(workshopId, input.CustomerId, cancellationToken))
        {
            return GarageErrors.Customer.NotFound;
        }

        var vehicle = Vehicle.Create(workshopId, input.CustomerId, input.RegistrationNumber, input.MakeModel, now);
        if (vehicle.IsError)
        {
            return vehicle.Errors;
        }

        dbContext.Vehicles.Add(vehicle.Value);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        var v = vehicle.Value;
        return new VehicleDto(v.Id, v.CustomerId, v.RegistrationNumber, v.MakeModel, null);
    }

    public async Task<ErrorOr<VehicleDto>> UpdateVehicleAsync(VehicleUpdateInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(input.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);

        var vehicle = await dbContext.Vehicles
            .Where(v => v.WorkshopId == input.WorkshopId && v.Id == input.VehicleId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (vehicle is null)
        {
            return GarageErrors.Vehicle.NotFound;
        }

        if (!await CustomerExistsAsync(input.WorkshopId, input.Vehicle.CustomerId, cancellationToken))
        {
            return GarageErrors.Customer.NotFound;
        }

        var updated = vehicle.Update(
            input.Vehicle.CustomerId,
            input.Vehicle.RegistrationNumber,
            input.Vehicle.MakeModel,
            input.Now);
        if (updated.IsError)
        {
            return updated.Errors;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        var vehicles = await LoadVehiclesAsync(input.WorkshopId, [vehicle.CustomerId], cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return vehicles.Single(v => v.Id == vehicle.Id);
    }

    private Task<bool> CustomerExistsAsync(Guid workshopId, Guid customerId, CancellationToken cancellationToken) =>
        dbContext.Customers.AsNoTracking().AnyAsync(c => c.WorkshopId == workshopId && c.Id == customerId, cancellationToken);

    private async Task<List<VehicleDto>> LoadVehiclesAsync(
        Guid workshopId,
        Guid[] customerIds,
        CancellationToken cancellationToken)
    {
        if (customerIds.Length == 0)
        {
            return [];
        }

        return await dbContext.Vehicles
            .AsNoTracking()
            .Where(v => v.WorkshopId == workshopId && customerIds.Contains(v.CustomerId))
            .OrderBy(v => v.RegistrationNormalized)
            .Select(v => new VehicleDto(
                v.Id,
                v.CustomerId,
                v.RegistrationNumber,
                v.MakeModel,
                (from j in dbContext.Jobs
                 join i in dbContext.JobIntakes on new { j.WorkshopId, JobId = j.Id } equals new { i.WorkshopId, i.JobId }
                 // A cancelled job may hold a mistyped reading; it should not raise a false "lower than last visit".
                 where j.WorkshopId == workshopId && j.VehicleId == v.Id && i.OdometerKm != null
                     && j.WorkStatus != JobWorkStatus.Cancelled
                 orderby j.OpenedAt descending
                 select i.OdometerKm).FirstOrDefault()))
            .ToListAsync(cancellationToken);
    }

    private static CustomerDto ToDto(Customer customer, IEnumerable<VehicleDto> vehicles) =>
        new(
            customer.Id,
            customer.Name,
            customer.Phone,
            customer.Email,
            customer.CreatedAt,
            vehicles.Where(v => v.CustomerId == customer.Id).ToArray());
}
