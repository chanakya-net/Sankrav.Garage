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

    /// <summary>
    /// Stored form of a customer's phone number. Staff type ten digits; an Indian mobile number gets its country
    /// code, so "98765 43210" is saved as "+91 98765 43210". Anything else is kept as typed.
    /// </summary>
    public static string FormatPhone(string? value)
    {
        var typed = value?.Trim() ?? string.Empty;
        var digits = NormalizePhone(typed);
        return digits.Length == 10 && IsMobileStart(digits[0]) && typed.All(IsPhoneCharacter)
            ? $"+91 {digits[..5]} {digits[5..]}"
            : typed;
    }

    /// <summary>
    /// The number as +91 and ten digits when it is an Indian mobile number, otherwise null. Ten digits saved before
    /// the country code was added count as Indian too.
    /// </summary>
    public static string? IndianMobile(string? value)
    {
        var phone = FormatPhone(value);
        if (!phone.StartsWith("+91", StringComparison.Ordinal) || !phone.Skip(1).All(IsPhoneCharacter))
        {
            return null;
        }

        var digits = NormalizePhone(phone);
        return digits.Length == 12 && IsMobileStart(digits[2]) ? "+" + digits : null;
    }

    /// <summary>The same number, whether or not +91 was saved with it.</summary>
    public static bool IsSameNumber(string? first, string? second) =>
        string.Equals(IndianMobile(first) ?? first?.Trim(), IndianMobile(second) ?? second?.Trim(), StringComparison.Ordinal);

    private static bool IsMobileStart(char digit) => digit is >= '6' and <= '9';

    private static bool IsPhoneCharacter(char c) => char.IsAsciiDigit(c) || c is ' ' or '-' or '(' or ')';

    public static string? TrimToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string? NormalizeOptionalEmail(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254)
        {
            return false;
        }

        foreach (var ch in email)
        {
            if (ch <= 0x20 || ch == 0x7F)
            {
                return false;
            }
        }

        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at > 64 || at != email.LastIndexOf('@'))
        {
            return false;
        }

        var local = email[..at];
        var domain = email[(at + 1)..];
        if (local.StartsWith('.') || local.EndsWith('.') || local.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return IsValidEmailDomain(domain);
    }

    /// <summary>Masks an Indian mobile number for public display, e.g. <c>+91 •••••• 0000</c>.</summary>
    public static string MaskPhone(string phone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        var digits = NormalizePhone(phone);
        return digits.Length < 4 ? "••••••" : $"+91 •••••• {digits[^4..]}";
    }

    /// <summary>Masks an email address for public display, e.g. <c>r•••@g•••.com</c>.</summary>
    public static string MaskEmail(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        var normalized = email.Trim().ToLowerInvariant();
        var at = normalized.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at >= normalized.Length - 1)
        {
            return "•••@•••";
        }

        var local = normalized[..at];
        var domain = normalized[(at + 1)..];
        var maskedLocal = $"{local[0]}•••";
        var dot = domain.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return $"{maskedLocal}@{domain[0]}•••";
        }

        return $"{maskedLocal}@{domain[0]}•••{domain[dot..]}";
    }

    private static bool IsValidEmailDomain(string domain)
    {
        if (domain.Length is < 3 or > 253
            || domain.StartsWith('.')
            || domain.EndsWith('.')
            || domain.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var labels = domain.Split('.');
        if (labels.Length < 2 || labels[^1].Length < 2 || !labels[^1].All(char.IsAsciiLetter))
        {
            return false;
        }

        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63
                || label.StartsWith('-')
                || label.EndsWith('-')
                || !label.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'))
            {
                return false;
            }
        }

        return true;
    }
}
