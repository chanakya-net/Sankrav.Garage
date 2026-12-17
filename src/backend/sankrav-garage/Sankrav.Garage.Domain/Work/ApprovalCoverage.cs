using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Domain.Work;

/// <summary>A line's latest decided approval item: what the customer said, about which quantity and price.</summary>
public sealed record LineDecision(
    ApprovalLineDecision Decision,
    decimal Quantity,
    long UnitPricePaise,
    string WordingHash,
    DateTimeOffset At);

/// <summary>Everything the coverage check needs about one live line.</summary>
public sealed record CoverageLine(
    Guid LineId,
    decimal PlannedQuantity,
    long? UnitPricePaise,
    decimal UsedQuantity,
    string WordingHash,
    LineDecision? Latest);

public sealed record LineCoverage(Guid LineId, LineApprovalStatus Status, LineApprovalNeed Need)
{
    public bool IsCovered => Status == LineApprovalStatus.Covered;
}

/// <summary>
/// The single answer to "is this work covered by an approval?". Each line is checked against its own latest
/// decision, because a customer can approve some items of a version and decline others. A line is covered when the
/// customer approved it, its planned and used quantities are not above the approved quantity and its unit price is
/// not above the approved price. Less of the same work goes ahead without a new approval. A declined line stays
/// declined until staff change its work, price or wording and ask again. Estimates, work entries, completion and
/// online decisions all call this.
/// </summary>
public static class ApprovalCoverage
{
    public static LineCoverage Evaluate(CoverageLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.UnitPricePaise is not { } price)
        {
            return new LineCoverage(line.LineId, LineApprovalStatus.NotPriced, LineApprovalNeed.NewLine);
        }

        if (line.Latest is not { } latest)
        {
            return Needs(line, LineApprovalNeed.NewLine);
        }

        if (latest.Decision == ApprovalLineDecision.Declined)
        {
            var unchanged = price == latest.UnitPricePaise
                && line.PlannedQuantity == latest.Quantity
                && string.Equals(line.WordingHash, latest.WordingHash, StringComparison.Ordinal);
            return unchanged
                ? new LineCoverage(line.LineId, LineApprovalStatus.Declined, LineApprovalNeed.None)
                : Needs(line, LineApprovalNeed.ChangedAfterDecline);
        }

        if (price > latest.UnitPricePaise)
        {
            return Needs(line, LineApprovalNeed.HigherPrice);
        }

        if (line.PlannedQuantity > latest.Quantity)
        {
            return Needs(line, LineApprovalNeed.MoreQuantity);
        }

        return line.UsedQuantity > latest.Quantity
            ? Needs(line, LineApprovalNeed.UsedMoreThanApproved)
            : new LineCoverage(line.LineId, LineApprovalStatus.Covered, LineApprovalNeed.None);
    }

    /// <summary>
    /// The job's state from its lines. Any line that is not covered (new, more, dearer or not yet priced) keeps the job
    /// waiting for approval, even when other lines were declined, so a pending approval is never hidden. Otherwise
    /// declined work still needs a decision.
    /// </summary>
    public static JobApprovalState JobState(IEnumerable<LineCoverage> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var list = lines as IReadOnlyCollection<LineCoverage> ?? lines.ToList();
        if (list.Any(l => l.Status is LineApprovalStatus.NeedsApproval or LineApprovalStatus.NotPriced))
        {
            return JobApprovalState.WaitingForApproval;
        }

        return list.Any(l => l.Status == LineApprovalStatus.Declined)
            ? JobApprovalState.CustomerDeclinedSome
            : JobApprovalState.None;
    }

    /// <summary>
    /// True when the line can be charged on the completion summary at what was actually used: approved, with the
    /// used quantity and the price not above what was approved.
    /// </summary>
    public static bool IsChargeCovered(CoverageLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Latest is { Decision: ApprovalLineDecision.Approved } latest
            && line.UnitPricePaise is { } price
            && price <= latest.UnitPricePaise
            && line.UsedQuantity <= latest.Quantity;
    }

    /// <summary>The total the customer has approved so far: each approved line at its approved quantity and price.</summary>
    public static long ApprovedTotal(IEnumerable<CoverageLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines
            .Where(l => l.Latest is { Decision: ApprovalLineDecision.Approved })
            .Sum(l => MoneyMath.LineTotal(l.Latest!.Quantity, l.Latest.UnitPricePaise));
    }

    private static LineCoverage Needs(CoverageLine line, LineApprovalNeed need) =>
        new(line.LineId, LineApprovalStatus.NeedsApproval, need);
}
