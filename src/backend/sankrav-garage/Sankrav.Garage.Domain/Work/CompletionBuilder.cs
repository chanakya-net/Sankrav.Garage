using ErrorOr;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Domain.Work;

public sealed record CompletionSourceLine(JobLine Line, CoverageLine Coverage);

public sealed record CompletionBuildInput(
    WorkshopReceiptSnapshot Workshop,
    Job Job,
    IReadOnlyList<CompletionSourceLine> Lines,
    string? DifferenceReason,
    string? ExternalBillNumber,
    DateTimeOffset Now);

/// <summary>
/// Totals the actual quantities into the completion summary. Declined lines and lines with nothing recorded are
/// listed but not charged. Every line with work recorded on it must be covered by an approval at what was actually
/// used; otherwise the summary is refused with the lines that need approval. A declined line with work recorded on it
/// (confirmed against the decline, or edited and used before it was approved again) is never silently dropped: it
/// counts as uncovered and blocks the summary. The approved total includes approved lines that were later removed,
/// so removing approved work is a difference that needs a reason.
/// </summary>
public static class CompletionBuilder
{
    public const int DifferenceReasonMinLength = 3;
    public const int DifferenceReasonMaxLength = 500;
    public const int BillNumberMaxLength = 40;

    public static ErrorOr<CompletionContentV1> Build(CompletionBuildInput input, out IReadOnlyList<Guid> uncovered)
    {
        ArgumentNullException.ThrowIfNull(input);
        var live = input.Lines.Where(l => !l.Line.IsRemoved).OrderBy(l => l.Line.SortOrder).ToArray();
        var declined = live.Where(l => l.Coverage.Latest?.Decision == ApprovalLineDecision.Declined
            && l.Coverage.UsedQuantity <= 0).ToArray();
        var charged = live.Except(declined).Where(l => l.Coverage.UsedQuantity > 0).ToArray();
        uncovered = charged.Where(l => !ApprovalCoverage.IsChargeCovered(l.Coverage)).Select(l => l.Line.Id).ToArray();
        if (uncovered.Count > 0)
        {
            return GarageErrors.Completion.LinesNeedApprovalFor(uncovered);
        }

        if (charged.Length == 0)
        {
            return GarageErrors.Completion.NothingCharged;
        }

        var bill = Trim(input.ExternalBillNumber);
        if (bill is { Length: > BillNumberMaxLength })
        {
            return GarageErrors.Completion.InvalidBillNumber;
        }

        var lines = charged.Select(ToSnapshot).ToArray();
        var total = lines.Sum(l => l.TotalPaise);
        var approvedTotal = ApprovalCoverage.ApprovedTotal(input.Lines.Select(l => l.Coverage));
        var difference = total - approvedTotal;
        var reason = Trim(input.DifferenceReason);
        if (difference != 0 && reason is not { Length: >= DifferenceReasonMinLength and <= DifferenceReasonMaxLength })
        {
            return GarageErrors.Completion.DifferenceReasonRequired;
        }

        var job = input.Job;
        return new CompletionContentV1(
            input.Workshop,
            job.JobNumber,
            job.OpenedAt,
            job.CustomerNameAtIntake,
            job.RegistrationAtIntake,
            job.MakeModelAtIntake,
            lines,
            declined.Select(Other).ToArray(),
            live.Except(declined).Except(charged).Select(Other).ToArray(),
            total,
            approvedTotal,
            difference,
            difference == 0 ? null : reason,
            bill,
            input.Now);
    }

    private static CompletionLineSnapshot ToSnapshot(CompletionSourceLine source)
    {
        var line = source.Line;
        var price = line.UnitPricePaise ?? 0;
        var used = source.Coverage.UsedQuantity;
        return new CompletionLineSnapshot(
            line.Id,
            line.Kind,
            line.Description,
            line.Unit,
            MoneyMath.FormatQuantity(source.Coverage.Latest?.Quantity ?? 0),
            MoneyMath.FormatQuantity(used),
            price,
            MoneyMath.LineTotal(used, price));
    }

    private static CompletionOtherLine Other(CompletionSourceLine source) =>
        new(source.Line.Id, source.Line.Kind, source.Line.Description);

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
