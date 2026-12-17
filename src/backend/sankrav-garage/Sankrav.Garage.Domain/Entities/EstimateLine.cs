using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Entities;

public sealed record EstimateLineCreateInput(
    Guid JobLineId,
    int SortOrder,
    JobLineKind Kind,
    string Description,
    string Unit,
    decimal Quantity,
    long UnitPricePaise,
    long TotalPaise,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    LineApprovalStatus Status,
    EstimateLineChange Change,
    string WordingHash)
{
    public bool NeedsApproval => Status == LineApprovalStatus.NeedsApproval;
}

/// <summary>
/// A line as it was frozen into an estimate version, kept beside the frozen content so versions can be compared and
/// approvals checked against exactly what the customer saw. Insert-only, like the version itself.
/// </summary>
public sealed class EstimateLine
{
    private EstimateLine()
    {
    }

    public Guid WorkshopId { get; private set; }
    public Guid DocumentId { get; private set; }
    public Guid JobLineId { get; private set; }
    public int SortOrder { get; private set; }
    public JobLineKind Kind { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public string Unit { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public long UnitPricePaise { get; private set; }
    public long TotalPaise { get; private set; }
    public string? ReasonNeeded { get; private set; }
    public string? ImpactIfNotDone { get; private set; }
    public bool NeedsApproval { get; private set; }
    public LineApprovalStatus Status { get; private set; }
    public EstimateLineChange Change { get; private set; }
    public string WordingHash { get; private set; } = string.Empty;

    public static EstimateLine Create(Guid workshopId, Guid documentId, EstimateLineCreateInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new EstimateLine
        {
            WorkshopId = workshopId,
            DocumentId = documentId,
            JobLineId = input.JobLineId,
            SortOrder = input.SortOrder,
            Kind = input.Kind,
            Description = input.Description,
            Unit = input.Unit,
            Quantity = input.Quantity,
            UnitPricePaise = input.UnitPricePaise,
            TotalPaise = input.TotalPaise,
            ReasonNeeded = input.ReasonNeeded,
            ImpactIfNotDone = input.ImpactIfNotDone,
            NeedsApproval = input.NeedsApproval,
            Status = input.Status,
            Change = input.Change,
            WordingHash = input.WordingHash,
        };
    }
}
