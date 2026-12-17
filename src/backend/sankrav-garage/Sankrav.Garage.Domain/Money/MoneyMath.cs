using System.Globalization;
using System.Text.RegularExpressions;

namespace Sankrav.Garage.Domain.Money;

/// <summary>
/// Money and quantity rules shared by every estimate, work entry and completion summary.
/// Amounts are whole paise (long). Quantities are decimals with at most three places and travel as text,
/// so binary floating point is never used, in the API or on the phone. Each line total is rounded once
/// (half away from zero, the same rule as Retail's SalePricingMath.RoundMoney), then the lines are added up.
/// </summary>
public static partial class MoneyMath
{
    public const int QuantityScale = 3;
    public const decimal MaxQuantity = 99_999.999m;
    public const long MaxUnitPricePaise = 10_000_000_000;

    public static long RoundMoney(decimal paise) =>
        (long)Math.Round(paise, 0, MidpointRounding.AwayFromZero);

    public static long LineTotal(decimal quantity, long unitPricePaise) =>
        RoundMoney(quantity * unitPricePaise);

    public static long Total(IEnumerable<(decimal Quantity, long UnitPricePaise)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Sum(l => LineTotal(l.Quantity, l.UnitPricePaise));
    }

    /// <summary>A planned or used quantity: above zero, at most three decimals and below the cap.</summary>
    public static bool IsValidQuantity(decimal quantity) =>
        quantity > 0 && quantity <= MaxQuantity && HasValidScale(quantity);

    /// <summary>A correction moves a total up or down, so it may be negative but never zero.</summary>
    public static bool IsValidCorrection(decimal quantity) =>
        quantity != 0 && Math.Abs(quantity) <= MaxQuantity && HasValidScale(quantity);

    public static bool IsValidUnitPrice(long unitPricePaise) =>
        unitPricePaise is >= 0 and <= MaxUnitPricePaise;

    /// <summary>Strict parse of quantity text such as "4", "3.5" or "-0.25". Exponents and commas are refused.</summary>
    public static bool TryParseQuantity(string? text, out decimal quantity)
    {
        quantity = 0;
        if (string.IsNullOrWhiteSpace(text) || !QuantityPattern().IsMatch(text.Trim()))
        {
            return false;
        }

        return decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out quantity);
    }

    /// <summary>Shortest exact text for a quantity: 4 → "4", 3.500 → "3.5".</summary>
    public static string FormatQuantity(decimal quantity) =>
        quantity.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool HasValidScale(decimal quantity) => decimal.Round(quantity, QuantityScale) == quantity;

    [GeneratedRegex(@"^-?\d{1,5}(\.\d{1,3})?$", RegexOptions.CultureInvariant)]
    private static partial Regex QuantityPattern();
}
