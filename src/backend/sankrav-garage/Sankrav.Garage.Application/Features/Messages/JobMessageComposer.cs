using System.Globalization;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Messages;

public sealed record JobMessageFacts(string WorkshopName, string WorkshopPhone, string Registration, string JobNumber)
{
    /// <summary>The new expected handover. Only the message about a delay needs it.</summary>
    public DateOnly? ReadyDate { get; init; }

    public override string ToString() => nameof(JobMessageFacts);
}

/// <summary>
/// Fills the newest published template of a message from the job. Null when there is none that fits. A template has
/// named fields, or numbered ones ("1", "2", …) that stand for the names listed here in that order.
/// </summary>
public static class JobMessageComposer
{
    public const string JobReceivedTemplate = "garage_job_received";
    public const string JobDelayedTemplate = "garage_job_delayed";
    public const string VehicleReadyTemplate = "garage_vehicle_ready";
    public const string JobCancelledTemplate = "garage_job_cancelled";

    // The order of the numbered fields in the approved wording. A new revision must keep it.
    private static readonly Dictionary<JobMessageKind, (string Key, string[] Fields)> Templates = new()
    {
        [JobMessageKind.JobReceived] = (JobReceivedTemplate, [TemplateFields.Workshop, "vehicle", "job_number", "phone"]),
        [JobMessageKind.JobDelayed] = (JobDelayedTemplate, ["vehicle", TemplateFields.Workshop, "ready_date", "phone"]),
        [JobMessageKind.VehicleReady] = (VehicleReadyTemplate, ["vehicle", TemplateFields.Workshop, "phone"]),
        [JobMessageKind.JobCancelled] = (JobCancelledTemplate, ["job_number", "vehicle", TemplateFields.Workshop, "phone"]),
    };

    public static string TemplateOf(JobMessageKind kind) => Templates[kind].Key;

    public static JobMessageContent? Compose(
        JobMessageKind kind,
        IReadOnlyList<MessageTemplate> templates,
        JobMessageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(facts);
        if (!Templates.TryGetValue(kind, out var expected)
            || TemplateFields.Newest(templates, expected.Key) is not { Header.Count: 0, Buttons.Count: 0 } template
            || FieldNames(template, expected.Fields) is not { } names
            || TemplateFields.Fill(template, names, field => ValueOf(field, facts)) is not { } body)
        {
            return null;
        }

        return new JobMessageContent(template.Key, template.Locale, template.Number, template.Category)
        {
            Body = [.. body.Select(f => new JobMessageField(f.Name, f.Value))],
        };
    }

    private static string[]? FieldNames(MessageTemplate template, string[] expected)
    {
        var names = template.Body.Select(f => f.Name).ToArray();
        if (template.Named)
        {
            return names.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)) ? names : null;
        }

        return names.SequenceEqual(expected.Select((_, index) => $"{index + 1}")) ? expected : null;
    }

    private static string? ValueOf(string field, JobMessageFacts facts) =>
        field switch
        {
            TemplateFields.Workshop => facts.WorkshopName,
            "phone" => facts.WorkshopPhone,
            "vehicle" => facts.Registration,
            "job_number" => facts.JobNumber,
            "ready_date" => facts.ReadyDate?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
            _ => null,
        };
}
