using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>Used unless Messaging:Enabled is true: nothing is sent and nothing is contacted.</summary>
public sealed class DisabledCustomerMessaging : ICustomerMessaging
{
    public bool IsEnabled => false;

    public string? ConsentNotice => null;

    public Task<ConsentOutcome> RegisterConsentAsync(CustomerConsent consent, CancellationToken cancellationToken) =>
        Task.FromResult(ConsentOutcome.Unavailable);

    public Task<CustomerMessageOutcome> SendAsync(CustomerMessage message, CancellationToken cancellationToken) =>
        Task.FromResult(CustomerMessageOutcome.Disabled);

    public Task<IReadOnlyList<MessageTemplate>> GetTemplatesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MessageTemplate>>([]);

    public Task<MessageDeliveryStatus?> GetStatusAsync(Guid messageId, CancellationToken cancellationToken) =>
        Task.FromResult<MessageDeliveryStatus?>(null);
}
