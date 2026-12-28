using System.Text.Json.Serialization;
using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Customers.Handlers;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
[Route("api/customers")]
public sealed class CustomersController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> SearchCustomers([FromQuery] string? search, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<IReadOnlyList<CustomerDto>>>(
            new SearchCustomersQuery(search),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpGet("{customerId:guid}")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> GetCustomer(Guid customerId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<CustomerDto>>(new GetCustomerQuery(customerId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> CreateCustomer([FromBody] CustomerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<CustomerDto>>(
            new CreateCustomerCommand(request.Name, request.Phone, request.Email, request.MessagesAllowed),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }

    [HttpPatch("{customerId:guid}")]
    [HttpPut("{customerId:guid}")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> UpdateCustomer(
        Guid customerId,
        [FromBody] UpdateCustomerRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<CustomerDto>>(
            new UpdateCustomerCommand(
                customerId, request.Name, request.Phone, request.Email, request.HasEmail, request.MessagesAllowed),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

[ApiController]
[Route("api/vehicles")]
public sealed class VehiclesController(IMessageBus bus) : ControllerBase
{
    [HttpPost]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> CreateVehicle([FromBody] VehicleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<VehicleDto>>(
            new CreateVehicleCommand(request.CustomerId, request.RegistrationNumber, request.MakeModel, request.FuelType),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }

    /// <summary>Edits a vehicle. A new customerId moves the vehicle to its new owner; old jobs keep the old customer.</summary>
    [HttpPatch("{vehicleId:guid}")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> UpdateVehicle(
        Guid vehicleId,
        [FromBody] VehicleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<VehicleDto>>(
            new UpdateVehicleCommand(vehicleId, request.CustomerId, request.RegistrationNumber, request.MakeModel, request.FuelType),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

/// <summary>Without <c>messagesAllowed</c> the customer is saved as not asked about WhatsApp messages.</summary>
public sealed record CustomerRequest(string Name, string Phone, string? Email = null, bool? MessagesAllowed = null);

/// <summary>
/// Distinguishes an omitted <c>email</c> property (leave unchanged) from an explicit <c>null</c>/blank value (clear email).
/// </summary>
public sealed class UpdateCustomerRequest
{
    public string Name { get; set; } = string.Empty;

    public string Phone { get; set; } = string.Empty;

    public string? Email
    {
        get;
        set
        {
            field = value;
            HasEmail = true;
        }
    }

    /// <summary>Omitted or null leaves the saved WhatsApp answer as it is.</summary>
    public bool? MessagesAllowed { get; set; }

    [JsonIgnore]
    public bool HasEmail { get; private set; }
}

public sealed record VehicleRequest(Guid CustomerId, string RegistrationNumber, string? MakeModel = null, string? FuelType = null);
