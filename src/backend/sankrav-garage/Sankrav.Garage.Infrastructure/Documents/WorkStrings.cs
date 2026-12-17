using System.Globalization;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>Customer-facing words for estimates, completion summaries, the approval page and the approval email.</summary>
public sealed record WorkStrings(
    string Language,
    string EstimateTitle,
    string CompletionTitle,
    string ItemLabel,
    string QuantityLabel,
    string RateLabel,
    string AmountLabel,
    string PartKind,
    string LabourKind,
    string ReasonLabel,
    string ImpactLabel,
    string TotalLabel,
    string ApprovedBeforeLabel,
    string NeedsApprovalLabel,
    string ChangesSectionFormat,
    string StatusApproved,
    string StatusDeclined,
    string StatusNeedsApproval,
    string ApprovedQuantityLabel,
    string UsedQuantityLabel,
    string DeclinedSection,
    string NotDoneSection,
    string ApprovedTotalLabel,
    string DifferenceLabel,
    string DifferenceReasonLabel,
    string BillNumberLabel,
    string CompletedOnLabel,
    string PageTitle,
    string IdentityIntro,
    string JobNumberInputLabel,
    string PhoneDigitsLabel,
    string ContinueButton,
    string WrongIdentity,
    string LockedTitle,
    string LockedBody,
    string ReplacedTitle,
    string ReplacedBody,
    string UnavailableTitle,
    string UnavailableBody,
    string StaffBrowserTitle,
    string StaffBrowserBody,
    string ApproveOption,
    string DeclineOption,
    string NoteLabel,
    string CommentLabel,
    string CommentHint,
    string ReviewButton,
    string ConfirmTitle,
    string DeclinedConsequence,
    string SubmitButton,
    string ChangeButton,
    string IncompleteError,
    string CommentError,
    string AnsweredTitle,
    string AnsweredBody,
    string ApprovedEarlierSection,
    string CallGarageFormat,
    string EmailSubjectFormat,
    string EmailIntroFormat,
    string EmailTotalFormat,
    string EmailLinkFormat,
    string EmailEndsFormat,
    string EmailIdentityHint,
    string EmailSafetyWarning,
    IReadOnlyDictionary<EstimateLineChange, string> Changes,
    string FinalAmountPromise);

public static class WorkLocalizer
{
    private const string RupeeSign = "₹";
    private static readonly Dictionary<string, WorkStrings> ByLanguage = Build();

    public static WorkStrings For(string? language)
    {
        var normalized = DocumentLanguages.NormalizeOrDefault(language);
        return ByLanguage.TryGetValue(normalized, out var strings) ? strings : ByLanguage[DocumentLanguages.Default];
    }

    public static IReadOnlyCollection<string> Languages => ByLanguage.Keys;

    public static string Kind(WorkStrings strings, JobLineKind kind)
    {
        ArgumentNullException.ThrowIfNull(strings);
        return kind == JobLineKind.Labour ? strings.LabourKind : strings.PartKind;
    }

    public static string Change(WorkStrings strings, EstimateLineChange change)
    {
        ArgumentNullException.ThrowIfNull(strings);
        return strings.Changes.TryGetValue(change, out var label) ? label : string.Empty;
    }

    /// <summary>Indian grouping (12,34,567.89) with the rupee sign, computed from whole paise without floating point.</summary>
    public static string Money(long paise)
    {
        var negative = paise < 0;
        var abs = negative ? -(decimal)paise : paise;
        var rupees = (long)decimal.Floor(abs / 100);
        var fraction = (int)(abs % 100);
        var digits = rupees.ToString(CultureInfo.InvariantCulture);
        var grouped = digits.Length <= 3 ? digits : GroupIndian(digits);
        var text = fraction == 0 ? grouped : $"{grouped}.{fraction.ToString("00", CultureInfo.InvariantCulture)}";
        return negative ? $"-{RupeeSign}{text}" : $"{RupeeSign}{text}";
    }

    private static string GroupIndian(string digits)
    {
        var last3 = digits[^3..];
        var rest = digits[..^3];
        var parts = new List<string>();
        while (rest.Length > 2)
        {
            parts.Insert(0, rest[^2..]);
            rest = rest[..^2];
        }

        if (rest.Length > 0)
        {
            parts.Insert(0, rest);
        }

        return string.Join(',', parts) + "," + last3;
    }

    private static Dictionary<string, WorkStrings> Build()
    {
        var dict = new Dictionary<string, WorkStrings>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in WorkStringsNorth.All.Concat(WorkStringsSouth.All))
        {
            dict[entry.Language] = entry;
        }

        return dict;
    }
}
