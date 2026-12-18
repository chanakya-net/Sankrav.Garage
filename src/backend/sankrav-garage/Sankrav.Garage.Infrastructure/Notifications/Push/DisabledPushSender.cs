using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Infrastructure.Notifications.Push;

/// <summary>Used when Firebase is not configured: nothing is ever sent.</summary>
public sealed class DisabledPushSender : IPushSender
{
    public bool IsEnabled => false;

    public Task<PushSendOutcome> SendAsync(PushMessage message, CancellationToken cancellationToken) =>
        Task.FromResult(PushSendOutcome.Rejected);
}
