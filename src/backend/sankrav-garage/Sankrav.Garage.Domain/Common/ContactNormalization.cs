namespace Sankrav.Garage.Domain.Common;

public static class ContactNormalization
{
    /// <summary>
    /// Search form of a registration number: upper-case letters and digits only, so
    /// "mh 12-ab 1234" and "MH12AB1234" match. The typed form is kept separately for display.
    /// </summary>
    public static string NormalizeRegistration(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : string.Concat(value.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();

    /// <summary>
    /// Display form of a registration number: always capitals, trimmed, with runs of spaces kept as one,
    /// so "kl 07  ab 1234" is stored and shown as "KL 07 AB 1234" whatever case it was typed in.
    /// </summary>
    public static string FormatRegistration(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>
    /// Search form of a phone number: digits only.
    /// </summary>
    public static string NormalizePhone(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : string.Concat(value.Where(char.IsAsciiDigit));

    public static string? TrimToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
