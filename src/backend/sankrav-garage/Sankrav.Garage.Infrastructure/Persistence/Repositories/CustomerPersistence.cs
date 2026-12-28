using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Customers.Abstractions;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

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

    public async Task<ErrorOr<CustomerDto>> GetCustomerAsync(
        Guid workshopId,
        Guid customerId,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var customer = await dbContext.Customers.AsNoTracking().SingleOrDefaultAsync(
            c => c.WorkshopId == workshopId && c.Id == customerId, cancellationToken);
        if (customer is null)
        {
            return GarageErrors.Customer.NotFound;
        }

        var vehicles = await LoadVehiclesAsync(workshopId, [customerId], cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToDto(customer, vehicles);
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

        var before = (customer.Name, customer.Phone, customer.Email);
        var allowedBefore = customer.MessagesAllowed;
        var updated = customer.Update(input.Name, input.Phone, input.Now, input.Email, input.UpdateEmail);
        if (updated.IsError)
        {
            return updated.Errors;
        }

        if (input.MemberId is { } memberId)
        {
            customer.AnswerMessages(input.MessagesAllowed, input.MessagesNotice, memberId, input.Now);
            var changes = CustomerChange.Diff(customer, before, memberId, input.Now);
            if (CustomerChange.MessagesAnswer(customer, allowedBefore, memberId, input.Now) is { } answer)
            {
                changes.Add(answer);
            }

            await CustomerChangeLog.RecordAsync(dbContext, changes, cancellationToken);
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

        var vehicle = Vehicle.Create(workshopId, input.CustomerId, input.RegistrationNumber, input.MakeModel, now, input.FuelType);
        if (vehicle.IsError)
        {
            return vehicle.Errors;
        }

        dbContext.Vehicles.Add(vehicle.Value);
        await dbContext.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        var v = vehicle.Value;
        return new VehicleDto(v.Id, v.CustomerId, v.RegistrationNumber, v.MakeModel, null, v.FuelType);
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

        var (fromCustomerId, fromRegistration) = (vehicle.CustomerId, vehicle.RegistrationNumber);
        var updated = vehicle.Update(
            input.Vehicle.CustomerId,
            input.Vehicle.RegistrationNumber,
            input.Vehicle.MakeModel,
            input.Now,
            input.Vehicle.FuelType);
        if (updated.IsError)
        {
            return updated.Errors;
        }

        if (input.MemberId is { } memberId && fromCustomerId != vehicle.CustomerId)
        {
            await RecordVehicleMoveAsync(vehicle, fromCustomerId, fromRegistration, memberId, input.Now, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        var vehicles = await LoadVehiclesAsync(input.WorkshopId, [vehicle.CustomerId], cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return vehicles.Single(v => v.Id == vehicle.Id);
    }

    /// <summary>
    /// A vehicle moved to another customer is recorded on both: "moved out" on the old owner and "moved in" on the new,
    /// with the registration, and on each one's open jobs.
    /// </summary>
    private async Task RecordVehicleMoveAsync(
        Vehicle vehicle,
        Guid fromCustomerId,
        string fromRegistration,
        Guid memberId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var customers = await dbContext.Customers
            .AsNoTracking()
            .Where(c => c.WorkshopId == vehicle.WorkshopId && (c.Id == fromCustomerId || c.Id == vehicle.CustomerId))
            .ToDictionaryAsync(c => c.Id, cancellationToken);
        await CustomerChangeLog.RecordAsync(
            dbContext,
            [
                CustomerChange.Record(
                    customers[fromCustomerId],
                    CustomerChange.VehicleMovedOutField,
                    fromRegistration,
                    null,
                    memberId,
                    now),
                CustomerChange.Record(
                    customers[vehicle.CustomerId],
                    CustomerChange.VehicleMovedInField,
                    null,
                    vehicle.RegistrationNumber,
                    memberId,
                    now),
            ],
            cancellationToken);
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
                 select i.OdometerKm).FirstOrDefault(),
                v.FuelType))
            .ToListAsync(cancellationToken);
    }

    private static CustomerDto ToDto(Customer customer, IEnumerable<VehicleDto> vehicles) =>
        new(
            customer.Id,
            customer.Name,
            customer.Phone,
            customer.Email,
            customer.CreatedAt,
            vehicles.Where(v => v.CustomerId == customer.Id).ToArray())
        {
            MessagesAllowed = customer.MessagesAllowed,
        };
}
