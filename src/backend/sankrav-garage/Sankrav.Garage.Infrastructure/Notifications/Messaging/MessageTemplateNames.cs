using MessageBridge.Contracts.V2;
using Sankrav.Garage.Application.Features.Approvals.Messages;
using Sankrav.Garage.Application.Features.Documents.Messages;
using Sankrav.Garage.Application.Features.Messages;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>
/// A template can have another ID in each Messages environment. Garage knows only its own names, and
/// <see cref="SankravMessaging"/> translates them with <see cref="MessagingOptions.TemplateNames"/>.
/// </summary>
internal sealed class MessageTemplateNames(IReadOnlyDictionary<string, string> published)
{
    /// <summary>Every template that Garage uses, by its own name.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        DocumentMessageComposer.CodeTemplateKey,
        DocumentMessageComposer.LinkTemplateKey,
        JobMessageComposer.JobReceivedTemplate,
        JobMessageComposer.JobDelayedTemplate,
        JobMessageComposer.VehicleReadyTemplate,
        JobMessageComposer.JobCancelledTemplate,
        ApprovalMessageComposer.TemplateKey,
    ];

    public bool AreValid =>
        published.All(pair => All.Contains(pair.Key) && UtilityWire.ValidId(pair.Value)
            && UtilityWire.ValidId(SankravMessaging.ConsentEventId(Guid.Empty.ToString("N"), pair.Value)))
        && All.Select(ToPublished).Distinct(StringComparer.Ordinal).Count() == All.Count;

    public string ToPublished(string name) => published.GetValueOrDefault(name, name);

    /// <summary>
    /// Null for a template that has one of Garage's names although the settings give that name to another one. Taking
    /// both would mix two different templates.
    /// </summary>
    public string? FromPublished(string id)
    {
        var name = All.FirstOrDefault(own => ToPublished(own) == id);
        return name ?? (All.Contains(id) ? null : id);
    }
}
