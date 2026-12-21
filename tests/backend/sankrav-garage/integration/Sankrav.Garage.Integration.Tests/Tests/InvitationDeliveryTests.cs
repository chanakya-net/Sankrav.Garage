using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class InvitationDeliveryTests(SharedPostgresFixture postgres)
{
    private const string Recipient = "invited@example.test";

    [Fact]
    public async Task LostReplyAndThrottle_PreserveOfferAndRespectDeadline_ThenPollAndCancelByChallenge()
    {
        await using var database = await postgres.CloneDatabaseAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var factory = new GarageApiFactory(database, timeProvider: clock);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "owner@example.test", "Workshop");
        using var client = owner.Client;
        var path = $"/api/workshops/{owner.Workshop.Id}/invitations";
        var invite = await CreateAsync(client, path);
        var provider = new Provider { SimulateOutage = true };
        await RunAsync(factory, provider, clock);
        var original = Assert.Single(provider.Registrations);
        Assert.Equal(new InvitationReference(invite.Id, 1, owner.Workshop.Id.ToString("D")), original.Offer);
        Assert.Equal(Recipient, original.Email);
        Assert.Equal("join", original.ReturnKey);

        clock.Advance(TimeSpan.FromSeconds(3));
        await RunAsync(factory, provider, clock);
        clock.Advance(TimeSpan.FromSeconds(59));
        await RunAsync(factory, provider, clock);
        Assert.Equal(2, provider.Registrations.Count);
        clock.Advance(TimeSpan.FromSeconds(2));
        await RunAsync(factory, provider, clock);
        Assert.Equal(3, provider.Registrations.Count);
        Assert.All(provider.Registrations, request => Assert.Equal(original, request));

        clock.Advance(TimeSpan.FromSeconds(31));
        await RunAsync(factory, provider, clock);
        var listed = Assert.Single((await client.GetFromJsonAsync<StaffInvitationDto[]>(path, GarageApiFactory.JsonOptions))!);
        Assert.Equal("Submitted", listed.DeliveryState);
        Assert.Equal("i***@example.test", listed.MaskedEmail);
        Assert.Equal(listed.MaskedEmail, listed.Email);
        using var deleted = await client.DeleteAsync($"{path}/{invite.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await RunAsync(factory, provider, clock);
        Assert.Equal(provider.Challenge, provider.Cancelled?.ChallengeId);
        Assert.Null(provider.CancelledOffer);
    }

    [Fact]
    public async Task WithdrawalDuringRegistration_RejectsLateSuccessAndCancelsByOfferOnce()
    {
        await using var database = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(database);
        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Asha", "owner@example.test", "Workshop");
        using var client = owner.Client;
        var path = $"/api/workshops/{owner.Workshop.Id}/invitations";
        var invite = await CreateAsync(client, path);
        var provider = new Provider
        {
            OnRegister = async () =>
            {
                using var response = await client.DeleteAsync($"{path}/{invite.Id}");
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            },
        };

        await RunAsync(factory, provider, TimeProvider.System);
        await RunAsync(factory, provider, TimeProvider.System);
        await RunAsync(factory, provider, TimeProvider.System);
        Assert.Equal(Assert.Single(provider.Registrations).Offer, provider.CancelledOffer);
        Assert.Null(provider.Cancelled);
        var listed = Assert.Single((await client.GetFromJsonAsync<StaffInvitationDto[]>(path, GarageApiFactory.JsonOptions))!);
        Assert.NotNull(listed.RevokedAt);
        Assert.Equal("Cancelled", listed.DeliveryState);
    }

    private static async Task<StaffInvitationDto> CreateAsync(HttpClient client, string path)
    {
        var input = new InviteStaffRequest(Recipient, WorkshopRole.Mechanic);
        using var result = await client.PostAsJsonAsync(path, input, GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        return await GarageActors.ReadAsync<StaffInvitationDto>(result);
    }

    private static async Task RunAsync(GarageApiFactory factory, Provider provider, TimeProvider clock)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        await new InvitationDelivery(context, provider, clock).RunAsync(TestContext.Current.CancellationToken);
    }

    private sealed class Provider : IInvitationClient
    {
        internal Guid Challenge { get; } = Guid.NewGuid();
        internal List<RegisterInvitation> Registrations { get; } = [];
        internal Func<Task>? OnRegister { get; init; }
        internal bool SimulateOutage { get; init; }
        internal InvitationLookup? Cancelled { get; private set; }
        internal InvitationReference? CancelledOffer { get; private set; }

        public async Task<InvitationStatus> RegisterAsync(RegisterInvitation request, CancellationToken ct)
        {
            Registrations.Add(request);
            if (SimulateOutage && Registrations.Count == 1)
            {
                throw new TimeoutException();
            }

            if (SimulateOutage && Registrations.Count == 2)
            {
                throw new IdentityClientException("throttled", 429) { RetryAfterSeconds = 60 };
            }

            if (OnRegister is not null)
            {
                await OnRegister();
            }

            return new InvitationStatus(request.Offer, Challenge, "Queued", "i***@example.test");
        }

        public Task<InvitationStatus> StatusAsync(InvitationLookup request, CancellationToken ct)
        {
            Assert.Equal(Challenge, request.ChallengeId);
            return Task.FromResult(new InvitationStatus(request.Offer, Challenge, "Submitted"));
        }

        public Task<InvitationStatus> CancelAsync(InvitationLookup request, CancellationToken ct)
        {
            Cancelled = request;
            return Task.FromResult(new InvitationStatus(request.Offer, request.ChallengeId, "Cancelled"));
        }

        public Task<InvitationStatus> CancelOfferAsync(InvitationReference offer, CancellationToken ct)
        {
            Assert.Null(CancelledOffer);
            CancelledOffer = offer;
            return Task.FromResult(new InvitationStatus(offer, Challenge, "Cancelled"));
        }

        public Task<InvitationEvidence> ResolveAsync(ResolveInvitation request, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
