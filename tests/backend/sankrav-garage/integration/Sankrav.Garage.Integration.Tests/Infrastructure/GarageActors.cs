using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

public sealed record WorkshopActor(WorkshopDto Workshop, AuthSessionResponse Session, HttpClient Client)
{
    public Guid MemberId => Session.ActiveWorkshop!.MemberId;
}

/// <summary>
/// Drives the real API to create owners, workshops and invited staff for job-book scenarios.
/// </summary>
public sealed class GarageActors(GarageApiFactory factory)
{
    public const string Password = "StagePass123!";

    public async Task<WorkshopActor> CreateOwnerWithWorkshopAsync(string name, string email, string workshopName)
    {
        var registered = await RegisterAndVerifyAsync(name, email);
        using var client = GarageApiFactory.WithBearer(factory.CreateClient(), registered.AccessToken);
        var resp = await client.PostAsJsonAsync(
            "/api/workshops",
            new WorkshopProfileRequest(workshopName, "+919876543210", "12 Main Road, Pune"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var created = (await resp.Content.ReadFromJsonAsync<CreateWorkshopResponse>(GarageApiFactory.JsonOptions))!;
        return new WorkshopActor(
            created.Workshop,
            created.Session,
            GarageApiFactory.WithBearer(factory.CreateClient(), created.Session.AccessToken));
    }

    public async Task<WorkshopActor> AddStaffAsync(WorkshopActor owner, string name, string email, WorkshopRole role)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var invite = await owner.Client.PostAsJsonAsync(
            $"/api/workshops/{owner.Workshop.Id}/invitations",
            new InviteStaffRequest(email, role),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var mail = factory.EmailSender.Invitations.Single(m => string.Equals(m.RecipientEmail, email, StringComparison.Ordinal));

        using var anonymous = factory.CreateClient();
        var accept = await anonymous.PostAsJsonAsync(
            "/api/invitations/accept",
            new AcceptInvitationRequest(mail.InvitationToken, name, Password),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        var session = (await accept.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
        return new WorkshopActor(owner.Workshop, session, GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken));
    }

    /// <summary>Signs in on a fresh client, as staff would on another phone.</summary>
    public async Task<WorkshopActor> SignInOnNewPhoneAsync(WorkshopActor actor, string email)
    {
        ArgumentNullException.ThrowIfNull(actor);
        using var anonymous = factory.CreateClient();
        var resp = await anonymous.PostAsJsonAsync(
            "/api/auth/sign-in",
            new SignInRequest(email, Password, actor.Workshop.Id),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var session = (await resp.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
        return actor with { Session = session, Client = GarageApiFactory.WithBearer(factory.CreateClient(), session.AccessToken) };
    }

    public static async Task<CustomerDto> CreateCustomerAsync(HttpClient client, string name, string phone)
    {
        var resp = await client.PostAsJsonAsync("/api/customers", new CustomerRequest(name, phone), GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<CustomerDto>(GarageApiFactory.JsonOptions))!;
    }

    public static async Task<VehicleDto> CreateVehicleAsync(HttpClient client, Guid customerId, string registration)
    {
        var resp = await client.PostAsJsonAsync(
            "/api/vehicles",
            new VehicleRequest(customerId, registration, "Maruti Swift"),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<VehicleDto>(GarageApiFactory.JsonOptions))!;
    }

    public static async Task<JobDetailDto> OpenJobAsync(
        HttpClient client,
        string customerName,
        string registration,
        Guid? assignee = null)
    {
        var customer = await CreateCustomerAsync(client, customerName, "+91 90000 11111");
        var vehicle = await CreateVehicleAsync(client, customer.Id, registration);
        var resp = await client.PostAsJsonAsync("/api/jobs", OpenRequest(customer, vehicle, assignee), GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<JobDetailDto>(GarageApiFactory.JsonOptions))!;
    }

    public static OpenJobRequest OpenRequest(CustomerDto customer, VehicleDto vehicle, Guid? assignee = null, Guid? key = null)
    {
        ArgumentNullException.ThrowIfNull(customer);
        ArgumentNullException.ThrowIfNull(vehicle);
        return new OpenJobRequest(
            key ?? Guid.NewGuid(),
            customer.Id,
            vehicle.Id,
            new JobIntakeDto(48_200, 4, "Brakes squeal", "General service", "Umbrella", "Scratch on rear bumper", 125_050),
            new DateOnly(2026, 12, 20),
            assignee);
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return (await response.Content.ReadFromJsonAsync<T>(GarageApiFactory.JsonOptions))!;
    }

    /// <summary>Registers and verifies a staff user; the session returned has no workshop yet.</summary>
    public async Task<AuthSessionResponse> RegisterAndVerifyAsync(string name, string email)
    {
        using var client = factory.CreateClient();
        var reg = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(name, email), GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);
        var code = await WaitForVerificationAsync(email);
        var verify = await client.PostAsJsonAsync(
            "/api/auth/verify-email",
            new VerifyEmailRequest(email, code.Code, Password),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<AuthSessionResponse>(GarageApiFactory.JsonOptions))!;
    }

    private async Task<VerificationEmailMessage> WaitForVerificationAsync(string email)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var match = factory.EmailSender.Verifications.FirstOrDefault(
                m => string.Equals(m.RecipientEmail, email, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Timed out waiting for verification email for {email}.");
    }
}

/// <summary>A clock the test moves forward by hand, used for the three-midnights ageing test.</summary>
public sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}
