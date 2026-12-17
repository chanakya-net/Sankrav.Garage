using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Domain.Work;

public sealed record EstimateSourceLine(JobLine Line, LineCoverage Coverage);

public sealed record EstimateBuildInput(
    WorkshopReceiptSnapshot Workshop,
    Job Job,
    IReadOnlyList<EstimateSourceLine> Lines,
    int? PreviousVersion,
    IReadOnlyList<EstimateLine> PreviousLines);

public sealed record BuiltEstimate(EstimateContentV1 Content, IReadOnlyList<EstimateLineCreateInput> Lines);

/// <summary>
/// Freezes the live, priced lines of a job into the next estimate version, with the reasons the customer will read,
/// whether each line needs approval (new, more or dearer), and what changed since the previous version.
/// Lines still waiting for a price are left out until an adviser prices them.
/// </summary>
public static class EstimateBuilder
{
    public static BuiltEstimate Build(EstimateBuildInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var previous = input.PreviousLines.ToDictionary(l => l.JobLineId);
        var lines = new List<EstimateLineCreateInput>();
        var sort = 0;
        var priced = input.Lines.Where(s => !s.Line.IsRemoved && s.Line.UnitPricePaise.HasValue).OrderBy(s => s.Line.SortOrder);
        foreach (var source in priced)
        {
            var line = source.Line;
            var price = line.UnitPricePaise!.Value;
            var change = previous.TryGetValue(line.Id, out var before) ? CompareWith(before, line) : EstimateLineChange.New;
            lines.Add(new EstimateLineCreateInput(
                line.Id,
                sort++,
                line.Kind,
                line.Description,
                line.Unit,
                line.PlannedQuantity,
                price,
                MoneyMath.LineTotal(line.PlannedQuantity, price),
                line.ReasonNeeded,
                line.ImpactIfNotDone,
                source.Coverage.Status,
                change,
                line.WordingHash));
        }

        var current = lines.Select(l => l.JobLineId).ToHashSet();
        var changes = lines.Where(l => l.Change != EstimateLineChange.Unchanged).Select(l => ToChange(l, previous))
            .Concat(input.PreviousLines.Where(p => !current.Contains(p.JobLineId)).Select(Removed))
            .ToArray();
        var content = new EstimateContentV1(
            input.Workshop,
            input.Job.JobNumber,
            input.Job.OpenedAt,
            input.Job.CustomerNameAtIntake,
            input.Job.RegistrationAtIntake,
            input.Job.MakeModelAtIntake,
            input.PreviousVersion,
            input.PreviousVersion is null ? null : PayableTotal(input.PreviousLines),
            lines.Select(ToSnapshot).ToArray(),
            changes,
            lines.Where(l => l.Status != LineApprovalStatus.Declined).Sum(l => l.TotalPaise),
            ApprovedBefore(lines),
            lines.Where(l => l.NeedsApproval).Sum(l => l.TotalPaise));
        return new BuiltEstimate(content, lines);
    }

    /// <summary>
    /// "Already approved" on this estimate: the lines on it that the customer's earlier answers already cover. A line
    /// asked about again (dearer or more) is in "needs approval" only, and a removed or declined line is in neither,
    /// so already approved plus needs approval is always the estimate's total. The job's approved total
    /// (WorkState.ApprovedTotalPaise, which keeps removed approved lines) is a different figure, for the Work tab and
    /// the completion summary.
    /// </summary>
    public static long ApprovedBefore(IEnumerable<EstimateLineCreateInput> lines) =>
        lines.Where(l => l.Status == LineApprovalStatus.Covered).Sum(l => l.TotalPaise);

    private static long PayableTotal(IEnumerable<EstimateLine> lines) =>
        lines.Where(l => l.Status != LineApprovalStatus.Declined).Sum(l => l.TotalPaise);

    /// <summary>The one change shown for a line: a price change first, then quantity, then wording.</summary>
    public static EstimateLineChange CompareWith(EstimateLine before, JobLine now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var price = now.UnitPricePaise ?? 0;
        if (price != before.UnitPricePaise)
        {
            return price > before.UnitPricePaise ? EstimateLineChange.Dearer : EstimateLineChange.Cheaper;
        }

        if (now.PlannedQuantity != before.Quantity)
        {
            return now.PlannedQuantity > before.Quantity ? EstimateLineChange.More : EstimateLineChange.Less;
        }

        return string.Equals(now.WordingHash, before.WordingHash, StringComparison.Ordinal)
            ? EstimateLineChange.Unchanged
            : EstimateLineChange.Reworded;
    }

    private static EstimateLineSnapshot ToSnapshot(EstimateLineCreateInput l) =>
        new(
            l.JobLineId,
            l.Kind,
            l.Description,
            l.Unit,
            MoneyMath.FormatQuantity(l.Quantity),
            l.UnitPricePaise,
            l.TotalPaise,
            l.ReasonNeeded,
            l.ImpactIfNotDone,
            l.NeedsApproval,
            l.Status,
            l.Change);

    private static EstimateChangeSnapshot ToChange(EstimateLineCreateInput l, Dictionary<Guid, EstimateLine> previous)
    {
        previous.TryGetValue(l.JobLineId, out var before);
        return new EstimateChangeSnapshot(
            l.JobLineId,
            l.Description,
            l.Change,
            before is null ? null : MoneyMath.FormatQuantity(before.Quantity),
            MoneyMath.FormatQuantity(l.Quantity),
            before?.UnitPricePaise,
            l.UnitPricePaise);
    }

    private static EstimateChangeSnapshot Removed(EstimateLine before) =>
        new(
            before.JobLineId,
            before.Description,
            EstimateLineChange.Removed,
            MoneyMath.FormatQuantity(before.Quantity),
            null,
            before.UnitPricePaise,
            null);
}
