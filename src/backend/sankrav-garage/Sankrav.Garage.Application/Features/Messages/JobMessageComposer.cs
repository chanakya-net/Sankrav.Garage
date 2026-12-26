using System.Text.RegularExpressions;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Messages;

public sealed record JobMessageFacts(string WorkshopName, string WorkshopPhone, string Registration, string JobNumber)
{
    public override string ToString() => nameof(JobMessageFacts);
}

/// <summary>
/// Fills the newest published template of a message from the job. Null when there is none that fits. A template has
/// named fields, or numbered ones ("1", "2", …) that stand for <see cref="JobReceivedFields"/> in that order.
/// </summary>
public static partial class JobMessageComposer
{
    public const string JobReceivedTemplate = "garage_job_received";

    // The order of the numbered fields in the approved wording. A new revision must keep it.
    private static readonly string[] JobReceivedFields = ["workshop", "vehicle", "job_number", "phone"];

    // The only language the drafts were written in.
    private const string Locale = "en-US";

    public static JobMessageContent? Compose(
        JobMessageKind kind,
        IReadOnlyList<MessageTemplate> templates,
        JobMessageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(facts);
        var template = kind == JobMessageKind.JobReceived
            ? templates
                .Where(t => t is { Key: JobReceivedTemplate, Locale: Locale, Variant: "Text", Category: "UTILITY" })
                .MaxBy(t => t.Number)
            : null;
        if (template is null || template.Header.Count > 0 || template.Buttons.Count > 0 || !HasExpectedFields(template))
        {
            return null;
        }

        var body = new List<JobMessageField>(template.Body.Count);
        foreach (var (index, field) in template.Body.Index())
        {
            var value = ValueOf(template.Named ? field.Name : JobReceivedFields[index], facts)?.Trim();
            if (string.IsNullOrEmpty(value) || value.Length > field.Limit || !IsAllowed(value))
            {
                return null;
            }

            body.Add(new JobMessageField(field.Name, value));
        }

        return new JobMessageContent(template.Key, template.Locale, template.Number, template.Category) { Body = body };
    }

    private static bool HasExpectedFields(MessageTemplate template)
    {
        var names = template.Body.Select(f => f.Name);
        var fits = template.Named
            ? names.Order(StringComparer.Ordinal).SequenceEqual(JobReceivedFields.Order(StringComparer.Ordinal))
            : names.SequenceEqual(JobReceivedFields.Select((_, index) => $"{index + 1}"));
        return fits && template.Body.All(f => f.Type == "Text");
    }

    private static string? ValueOf(string field, JobMessageFacts facts) =>
        field switch
        {
            "workshop" => facts.WorkshopName,
            "phone" => facts.WorkshopPhone,
            "vehicle" => facts.Registration,
            "job_number" => facts.JobNumber,
            _ => null,
        };

    // What Messages refuses in a Text field (TemplateSchema.Accepts): line breaks, links, braces and sign-in codes.
    internal static bool IsAllowed(string value) =>
        !value.Any(c => char.IsControl(c) || c is '{' or '}')
        && !value.Contains("://", StringComparison.Ordinal)
        && !SignInCode().IsMatch(value);

    [GeneratedRegex(
        @"\b(otp|one[ -]?time (password|code|passcode)|verification code|login code|sign[ -]?in code)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignInCode();
}
