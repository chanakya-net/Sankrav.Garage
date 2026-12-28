using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Customers.Abstractions;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Application.Features.Customers.Handlers;

public sealed record SearchCustomersQuery(string? Search);

public sealed class SearchCustomersQueryHandler(ICustomerPersistence persistence, ICurrentStaffContext currentStaff)
{
    public const int MaxResults = 20;

    public async Task<ErrorOr<IReadOnlyList<CustomerDto>>> Handle(
        SearchCustomersQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var term = query.Search?.Trim() ?? string.Empty;
        if (term.Length == 0)
        {
            return ErrorOrFactory.From<IReadOnlyList<CustomerDto>>(Array.Empty<CustomerDto>());
        }

        var results = await persistence.SearchAsync(
            new CustomerSearch(scope.Value.WorkshopId, term, MaxResults),
            cancellationToken);
        return ErrorOrFactory.From(results);
    }
}

public sealed class SearchCustomersQueryValidator : AbstractValidator<SearchCustomersQuery>
{
    public SearchCustomersQueryValidator() => RuleFor(x => x.Search).MaximumLength(100);
}

public sealed record GetCustomerQuery(Guid CustomerId);

public sealed class GetCustomerQueryHandler(ICustomerPersistence persistence, ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<CustomerDto>> Handle(GetCustomerQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.GetCustomerAsync(scope.Value.WorkshopId, query.CustomerId, cancellationToken);
    }
}

public sealed record CreateCustomerCommand(string Name, string Phone, string? Email = null, bool? MessagesAllowed = null);

public sealed class CreateCustomerCommandValidator : AbstractValidator<CreateCustomerCommand>
{
    public CreateCustomerCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Customer.NameMaxLength);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(Customer.PhoneMaxLength);
        RuleFor(x => x.Email).MaximumLength(Customer.EmailMaxLength);
    }
}

public sealed class CreateCustomerCommandHandler(
    ICustomerPersistence persistence,
    ICurrentStaffContext currentStaff,
    ICustomerMessaging messaging,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<CustomerDto>> Handle(CreateCustomerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var customer = Customer.Create(
            scope.Value.WorkshopId,
            command.Name,
            command.Phone,
            timeProvider.GetUtcNow(),
            command.Email);
        if (customer.IsError)
        {
            return customer.Errors;
        }

        customer.Value.AnswerMessages(
            command.MessagesAllowed, messaging.ConsentNotice, scope.Value.MemberId, timeProvider.GetUtcNow());
        return await persistence.CreateCustomerAsync(customer.Value, cancellationToken);
    }
}

public sealed record UpdateCustomerCommand(
    Guid CustomerId,
    string Name,
    string Phone,
    string? Email = null,
    bool UpdateEmail = true,
    bool? MessagesAllowed = null);

public sealed class UpdateCustomerCommandValidator : AbstractValidator<UpdateCustomerCommand>
{
    public UpdateCustomerCommandValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Customer.NameMaxLength);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(Customer.PhoneMaxLength);
        RuleFor(x => x.Email).MaximumLength(Customer.EmailMaxLength);
    }
}

public sealed class UpdateCustomerCommandHandler(
    ICustomerPersistence persistence,
    ICurrentStaffContext currentStaff,
    ICustomerMessaging messaging,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<CustomerDto>> Handle(UpdateCustomerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.UpdateCustomerAsync(
            new CustomerUpdateInput(
                scope.Value.WorkshopId,
                command.CustomerId,
                command.Name,
                command.Phone,
                command.Email,
                timeProvider.GetUtcNow(),
                command.UpdateEmail,
                scope.Value.MemberId)
            {
                MessagesAllowed = command.MessagesAllowed,
                MessagesNotice = messaging.ConsentNotice,
            },
            cancellationToken);
    }
}

public sealed record CreateVehicleCommand(Guid CustomerId, string RegistrationNumber, string? MakeModel, string? FuelType = null);

public sealed class CreateVehicleCommandValidator : AbstractValidator<CreateVehicleCommand>
{
    public CreateVehicleCommandValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.RegistrationNumber).NotEmpty().MaximumLength(Vehicle.RegistrationMaxLength);
        RuleFor(x => x.MakeModel).MaximumLength(Vehicle.MakeModelMaxLength);
        RuleFor(x => x.FuelType).Must(Vehicle.IsValidFuelType);
    }
}

public sealed class CreateVehicleCommandHandler(
    ICustomerPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<VehicleDto>> Handle(CreateVehicleCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.CreateVehicleAsync(
            scope.Value.WorkshopId,
            new VehicleInput(command.CustomerId, command.RegistrationNumber, command.MakeModel, command.FuelType),
            timeProvider.GetUtcNow(),
            cancellationToken);
    }
}

public sealed record UpdateVehicleCommand(
    Guid VehicleId,
    Guid CustomerId,
    string RegistrationNumber,
    string? MakeModel,
    string? FuelType = null);

public sealed class UpdateVehicleCommandValidator : AbstractValidator<UpdateVehicleCommand>
{
    public UpdateVehicleCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.RegistrationNumber).NotEmpty().MaximumLength(Vehicle.RegistrationMaxLength);
        RuleFor(x => x.MakeModel).MaximumLength(Vehicle.MakeModelMaxLength);
        RuleFor(x => x.FuelType).Must(Vehicle.IsValidFuelType);
    }
}

public sealed class UpdateVehicleCommandHandler(
    ICustomerPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<VehicleDto>> Handle(UpdateVehicleCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.UpdateVehicleAsync(
            new VehicleUpdateInput(
                scope.Value.WorkshopId,
                command.VehicleId,
                new VehicleInput(command.CustomerId, command.RegistrationNumber, command.MakeModel, command.FuelType),
                timeProvider.GetUtcNow(),
                scope.Value.MemberId),
            cancellationToken);
    }
}
