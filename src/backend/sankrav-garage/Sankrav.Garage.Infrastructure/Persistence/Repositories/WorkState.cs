using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Work;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>The customer's latest answer on one line, with what the staff screens show beside it.</summary>
internal sealed record LatestLineDecision(
    Guid JobLineId,
    Guid ApprovalId,
    Guid DocumentId,
    ApprovalLineDecision Decision,
    decimal Quantity,
    long UnitPricePaise,
    string WordingHash,
    string? CustomerNote,
    string? CustomerComment,
    ApprovalMethod Method,
    DateTimeOffset At)
{
    public LineDecision ToCoverage() => new(Decision, Quantity, UnitPricePaise, WordingHash, At);
}

/// <summary>
/// A job's lines, work entries and latest answers, with the coverage check worked out for every live line.
/// Loaded inside the caller's transaction; lines are tracked when the caller will change them.
/// </summary>
internal sealed class WorkState
{
    private WorkState(
        List<JobLine> lines,
        List<WorkEntry> entries,
        Dictionary<Guid, LatestLineDecision> decisions)
    {
        AllLines = lines;
        Entries = entries;
        Decisions = decisions;
        UsedByLine = entries
            .GroupBy(e => e.JobLineId)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Quantity));
        Recompute();
    }

    public List<JobLine> AllLines { get; }
    public IEnumerable<JobLine> LiveLines => AllLines.Where(l => l.RemovedAt is null);
    public List<WorkEntry> Entries { get; }
    public Dictionary<Guid, LatestLineDecision> Decisions { get; }
    public Dictionary<Guid, decimal> UsedByLine { get; private set; }
    public Dictionary<Guid, CoverageLine> CoverageLines { get; } = [];
    public Dictionary<Guid, LineCoverage> Coverage { get; } = [];

    public static async Task<WorkState> LoadAsync(
        GarageDbContext dbContext,
        Guid workshopId,
        Guid jobId,
        bool track,
        CancellationToken cancellationToken)
    {
        var lineQuery = dbContext.JobLines.Where(l => l.WorkshopId == workshopId && l.JobId == jobId);
        var lines = await (track ? lineQuery.AsTracking() : lineQuery.AsNoTracking())
            .OrderBy(l => l.SortOrder)
            .ToListAsync(cancellationToken);
        var entries = await dbContext.WorkEntries
            .AsNoTracking()
            .Where(e => e.WorkshopId == workshopId && e.JobId == jobId)
            .OrderBy(e => e.CreatedAt)
            .ToListAsync(cancellationToken);
        var decisions = await LoadDecisionsAsync(dbContext, workshopId, jobId, cancellationToken);
        return new WorkState(lines, entries, decisions);
    }

    public static async Task<Dictionary<Guid, LatestLineDecision>> LoadDecisionsAsync(
        GarageDbContext dbContext,
        Guid workshopId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from al in dbContext.ApprovalLines.AsNoTracking()
            join a in dbContext.Approvals.AsNoTracking()
                on new { al.WorkshopId, Id = al.ApprovalId } equals new { a.WorkshopId, a.Id }
            join d in dbContext.DocumentVersions.AsNoTracking()
                on new { a.WorkshopId, Id = a.DocumentId } equals new { d.WorkshopId, d.Id }
            where a.WorkshopId == workshopId && a.JobId == jobId
            select new
            {
                Decision = new LatestLineDecision(
                    al.JobLineId,
                    a.Id,
                    a.DocumentId,
                    al.Decision,
                    al.Quantity,
                    al.UnitPricePaise,
                    al.WordingHash,
                    al.CustomerNote,
                    a.CustomerComment,
                    a.Method,
                    a.At),
                d.Version,
            })
            .ToListAsync(cancellationToken);

        // Two answers can carry the same timestamp; the newer estimate version wins, then the approval ID, so the
        // latest decision never depends on the order PostgreSQL returned the rows in.
        return rows
            .GroupBy(r => r.Decision.JobLineId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(r => r.Decision.At)
                    .ThenByDescending(r => r.Version)
                    .ThenByDescending(r => r.Decision.ApprovalId)
                    .First()
                    .Decision);
    }

    public void AddEntry(WorkEntry entry)
    {
        Entries.Add(entry);
        UsedByLine = Entries.GroupBy(e => e.JobLineId).ToDictionary(g => g.Key, g => g.Sum(e => e.Quantity));
        Recompute();
    }

    public decimal UsedOf(Guid lineId) => UsedByLine.GetValueOrDefault(lineId);

    /// <summary>
    /// What the customer has approved so far, removed lines included: an approved line that staff later removed was
    /// still approved. The Work tab and the completion summary use this, so the two never disagree. A new estimate's
    /// "already approved" is narrower (EstimateBuilder.ApprovedBefore): only the lines on that estimate that are still
    /// covered, so it never counts a line twice when the line is asked about again.
    /// </summary>
    public long ApprovedTotalPaise => ApprovalCoverage.ApprovedTotal(AllLines.Select(CoverageLineFor));

    /// <summary>
    /// The coverage input for any line, removed or not. Removed lines are not part of the job's state, but an approved
    /// line that was later removed still counts in the approved total on the completion summary.
    /// </summary>
    public CoverageLine CoverageLineFor(JobLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return CoverageLines.TryGetValue(line.Id, out var live) ? live : BuildCoverageLine(line);
    }

    /// <summary>Works out coverage for every live line again, after the caller changed a line, an answer or an entry.</summary>
    public void Recompute(IReadOnlyDictionary<Guid, LatestLineDecision>? newDecisions = null)
    {
        if (newDecisions is not null)
        {
            foreach (var (lineId, decision) in newDecisions)
            {
                Decisions[lineId] = decision;
            }
        }

        CoverageLines.Clear();
        Coverage.Clear();
        foreach (var line in LiveLines)
        {
            var coverageLine = BuildCoverageLine(line);
            CoverageLines[line.Id] = coverageLine;
            Coverage[line.Id] = ApprovalCoverage.Evaluate(coverageLine);
        }
    }

    private CoverageLine BuildCoverageLine(JobLine line) =>
        new(
            line.Id,
            line.PlannedQuantity,
            line.UnitPricePaise,
            UsedOf(line.Id),
            line.WordingHash,
            Decisions.TryGetValue(line.Id, out var latest) ? latest.ToCoverage() : null);

    /// <summary>
    /// Stores the job's approval state and each line's attention mark. Must run in the same transaction as the change
    /// that caused it, so the job book never shows a stale state.
    /// </summary>
    public void ApplyTo(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        foreach (var line in LiveLines)
        {
            line.SetAttention(AttentionFor(line));
        }

        job.SetApprovalState(ApprovalCoverage.JobState(Coverage.Values));
    }

    public JobLineAttention AttentionFor(JobLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (UsedOf(line.Id) <= 0 || !Coverage.TryGetValue(line.Id, out var coverage))
        {
            return JobLineAttention.None;
        }

        if (Decisions.TryGetValue(line.Id, out var latest) && latest.Decision == ApprovalLineDecision.Declined)
        {
            return JobLineAttention.UsedOnDeclined;
        }

        return coverage.Status is LineApprovalStatus.NeedsApproval or LineApprovalStatus.NotPriced
            ? JobLineAttention.UsedWithoutApproval
            : JobLineAttention.None;
    }
}
