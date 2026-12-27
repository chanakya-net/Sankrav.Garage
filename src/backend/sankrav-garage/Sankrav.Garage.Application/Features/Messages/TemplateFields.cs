using System.Text.RegularExpressions;
using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Application.Features.Messages;

/// <summary>Finds a published template and fills its text fields within the limits Messages checks.</summary>
public static partial class TemplateFields
{
    public const string Workshop = "workshop";

    // The only language the templates were written in.
    private const string Locale = "en-US";

    private const char Ellipsis = '…';

    /// <summary>The newest published revision, or null.</summary>
    public static MessageTemplate? Newest(IReadOnlyList<MessageTemplate> templates, string key, string category = "UTILITY")
    {
        ArgumentNullException.ThrowIfNull(templates);
        return templates
            .Where(t => t.Key == key && t.Category == category && t is { Locale: Locale, Variant: "Text" })
            .MaxBy(t => t.Number);
    }

    /// <summary>
    /// Null when a value is missing or Messages would refuse it. <paramref name="names"/> are Garage's names for the
    /// fields, in the order of the template. Only the workshop's name is shortened: any other value would mislead.
    /// </summary>
    public static IReadOnlyList<MessageField>? Fill(
        MessageTemplate template,
        IReadOnlyList<string> names,
        Func<string, string?> valueOf)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(valueOf);
        var body = new List<MessageField>(template.Body.Count);
        foreach (var (index, field) in template.Body.Index())
        {
            var value = valueOf(names[index])?.Trim();
            if (value is not null && names[index] == Workshop)
            {
                value = Shorten(value, field.Limit);
            }

            if (field.Type != "Text" || string.IsNullOrEmpty(value) || value.Length > field.Limit || !IsAllowed(value))
            {
                return null;
            }

            body.Add(new MessageField(field.Name, value));
        }

        return body;
    }

    internal static string Shorten(string value, int limit)
    {
        if (value.Length <= limit || limit < 2)
        {
            return value;
        }

        // Never cut a character that takes two UTF-16 units in half.
        var length = char.IsHighSurrogate(value[limit - 2]) ? limit - 2 : limit - 1;
        return value[..length].TrimEnd() + Ellipsis;
    }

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
