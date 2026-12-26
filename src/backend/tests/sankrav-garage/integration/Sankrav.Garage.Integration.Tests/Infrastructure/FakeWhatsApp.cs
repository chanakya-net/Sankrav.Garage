using System.Collections.Concurrent;
using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

/// <summary>Stands in for Sankrav Messages with the templates of a job and its intake receipt published.</summary>
internal sealed class FakeWhatsApp : ICustomerMessaging
{
    public ConcurrentQueue<CustomerMessage> Sent { get; } = new();

    public bool IsEnabled { get; set; } = true;

    public string? ConsentNotice { get; set; } = "notice-v1";

    public ConcurrentQueue<CustomerConsent> Consents { get; } = new();

    public ConsentOutcome ConsentAnswer { get; set; } = ConsentOutcome.Registered;

    public CustomerMessageOutcome Outcome { get; set; } = CustomerMessageOutcome.Queued;

    public MessageDeliveryStatus? Status { get; set; }

    public bool StatusFails { get; set; }

    public bool Crashes { get; set; }

    public Task<ConsentOutcome> RegisterConsentAsync(CustomerConsent consent, CancellationToken cancellationToken)
    {
        Consents.Enqueue(consent);
        return Task.FromResult(ConsentAnswer);
    }

    public Task<CustomerMessageOutcome> SendAsync(CustomerMessage message, CancellationToken cancellationToken)
    {
        Sent.Enqueue(message);
        return Crashes ? throw new InvalidOperationException("Stopped here") : Task.FromResult(Outcome);
    }

    public Task<IReadOnlyList<MessageTemplate>> GetTemplatesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MessageTemplate>>(
        [
            new("garage_job_received", "en-US", "Text", 1, "UTILITY")
            {
                Body = [new("1", "Text", 64), new("2", "Text", 64), new("3", "Text", 64), new("4", "Text", 64)],
            },
            new("garage_intake_form", "en-US", "Text", 2, "AUTHENTICATION") { Body = [new("1", "Text", 15)] },
            new("garage_document_ready", "en-US", "Text", 1, "UTILITY")
            {
                Named = true,
                Body = [new("workshop", "Text", 64), new("document", "Text", 64), new("vehicle", "Text", 64), new("phone", "Text", 64)],
                Buttons = [new(0, "URL", "https://garage.sankrav.com/", 128)],
            },
        ]);

    public Task<MessageDeliveryStatus?> GetStatusAsync(Guid messageId, CancellationToken cancellationToken) =>
        StatusFails ? throw new HttpRequestException("Messages is down") : Task.FromResult(Status);
}
