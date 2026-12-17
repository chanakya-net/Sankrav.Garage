namespace Sankrav.Garage.Domain.Documents;

/// <summary>
/// Supported document and access-code email languages (matching the 9 PWA locales).
/// </summary>
public static class DocumentLanguages
{
    public const string Default = "en-IN";

    public static readonly IReadOnlyList<string> Supported =
    [
        "en-IN",
        "hi-IN",
        "ta-IN",
        "te-IN",
        "bn-IN",
        "ml-IN",
        "kn-IN",
        "mr-IN",
        "gu-IN",
    ];

    private static readonly Dictionary<string, string> Lookup =
        Supported.ToDictionary(lang => lang, StringComparer.OrdinalIgnoreCase);

    public static bool TryNormalize(string? value, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            normalized = Default;
            return true;
        }

        if (Lookup.TryGetValue(value.Trim(), out var match))
        {
            normalized = match;
            return true;
        }

        normalized = string.Empty;
        return false;
    }

    public static string NormalizeOrDefault(string? value) =>
        TryNormalize(value, out var normalized) ? normalized : Default;
}
