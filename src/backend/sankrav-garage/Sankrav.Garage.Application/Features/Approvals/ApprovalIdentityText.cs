namespace Sankrav.Garage.Application.Features.Approvals;

/// <summary>
/// How the approval page reads what the customer types. The stored identity hash is made from the same normal forms,
/// so "#1042" and "1042", or "+91 98765 43210" and "543210", match.
/// </summary>
public static class ApprovalIdentityText
{
    public const int PhoneDigitsChecked = 6;

    public static string NormalizeJobNumber(string? raw) =>
        (raw ?? string.Empty).Trim().TrimStart('#').Trim().ToUpperInvariant();

    public static string LastPhoneDigits(string? raw)
    {
        var digits = new string((raw ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        return digits.Length <= PhoneDigitsChecked ? digits : digits[^PhoneDigitsChecked..];
    }
}
