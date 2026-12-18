using System.Globalization;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Documents;

public sealed record DocumentStrings(
    string Language,
    string FontFamily,
    string ReceiptTitle,
    string NotAnInvoice,
    string VersionLabel,
    string DateLabel,
    string JobNumberLabel,
    string ExpectedHandoverLabel,
    string CustomerSection,
    string CustomerNameLabel,
    string CustomerPhoneLabel,
    string VehicleSection,
    string RegistrationLabel,
    string MakeModelLabel,
    string IntakeSection,
    string OdometerLabel,
    string OdometerUnit,
    string FuelLevelLabel,
    string ComplaintLabel,
    string RequestedWorkLabel,
    string BelongingsLabel,
    string ExistingDamageLabel,
    string RoughEstimateLabel,
    string PhotosSection,
    string NotRecorded,
    string DownloadPdf,
    string PdfNotReady,
    string CodePromptTitle,
    string CodePromptSubtitle,
    string CodeInputLabel,
    string CodeInputPlaceholder,
    string CodeSubmitButton,
    string CheckSpamHint,
    string LostCodeHint,
    string WrongCodeError,
    string LockedHourlyError,
    string LockedResendError,
    string LinkUnavailableTitle,
    string LinkUnavailableBody,
    string EmailSubjectFormat,
    string EmailGreeting,
    string EmailCodeLineFormat,
    string EmailEndsLineFormat,
    string EmailDoNotShareWarning,
    IReadOnlyDictionary<PhotoKind, string> PhotoKinds,
    IReadOnlyList<string> FuelSteps);

public static class DocumentLocalizer
{
    private static readonly Dictionary<string, DocumentStrings> ByLanguage = BuildCatalog();

    public static DocumentStrings For(string? language)
    {
        var normalized = DocumentLanguages.NormalizeOrDefault(language);
        return ByLanguage.TryGetValue(normalized, out var strings) ? strings : ByLanguage[DocumentLanguages.Default];
    }

    public static string FormatWorkshopDateTime(DateTimeOffset instant, string timeZoneId)
    {
        var tz = ResolveTimeZone(timeZoneId);
        var local = TimeZoneInfo.ConvertTime(instant, tz);
        return local.ToString("dd MMM yyyy, hh:mm tt", CultureInfo.InvariantCulture);
    }

    public static string FormatWorkshopDate(DateTimeOffset instant, string timeZoneId)
    {
        var tz = ResolveTimeZone(timeZoneId);
        var local = TimeZoneInfo.ConvertTime(instant, tz);
        return local.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
    }

    public static string FormatFuel(DocumentStrings strings, int? fuelLevel)
    {
        ArgumentNullException.ThrowIfNull(strings);
        if (fuelLevel is null || fuelLevel < 0 || fuelLevel >= strings.FuelSteps.Count)
        {
            return strings.NotRecorded;
        }

        return strings.FuelSteps[fuelLevel.Value];
    }

    public static string PhotoKindLabel(DocumentStrings strings, PhotoKind kind)
    {
        ArgumentNullException.ThrowIfNull(strings);
        return strings.PhotoKinds.TryGetValue(kind, out var label) ? label : kind.ToString();
    }

    private static TimeZoneInfo ResolveTimeZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    private static Dictionary<string, DocumentStrings> BuildCatalog()
    {
        var dict = new Dictionary<string, DocumentStrings>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in DocumentStringsNorth.All)
        {
            dict[entry.Language] = entry;
        }

        foreach (var entry in DocumentStringsSouth.All)
        {
            dict[entry.Language] = entry;
        }

        return dict;
    }
}
