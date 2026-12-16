using System.Globalization;

namespace Sankrav.Garage.Domain.Jobs;

/// <summary>
/// One field change recorded in a job event. Values are stored as invariant text.
/// </summary>
public sealed record JobFieldChange(string Field, string? From, string? To)
{
    public static void Track<T>(List<JobFieldChange> changes, string field, T? from, T? to)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var fromText = Format(from);
        var toText = Format(to);
        if (!string.Equals(fromText, toText, StringComparison.Ordinal))
        {
            changes.Add(new JobFieldChange(field, fromText, toText));
        }
    }

    private static string? Format<T>(T? value) =>
        value switch
        {
            null => null,
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
}
