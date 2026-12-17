using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Documents;

/// <summary>A frozen estimate line. Quantities are text so no reader turns them into binary floating point.</summary>
public sealed record EstimateLineSnapshot(
    Guid LineId,
    JobLineKind Kind,
    string Description,
    string Unit,
    string Quantity,
    long UnitPricePaise,
    long TotalPaise,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    bool NeedsApproval,
    LineApprovalStatus Status,
    EstimateLineChange Change);

/// <summary>One entry in "what changed since the last version".</summary>
public sealed record EstimateChangeSnapshot(
    Guid LineId,
    string Description,
    EstimateLineChange Change,
    string? FromQuantity,
    string? ToQuantity,
    long? FromUnitPricePaise,
    long? ToUnitPricePaise);

/// <summary>
/// Frozen content of an estimate version (schema 1). Declined lines are listed but not in the total. Sending an
/// estimate is not an approval: the customer answers the lines that need approval on the approval page.
/// </summary>
public sealed record EstimateContentV1(
    WorkshopReceiptSnapshot Workshop,
    string JobNumber,
    DateTimeOffset JobOpenedAt,
    string CustomerName,
    string VehicleRegistration,
    string? VehicleMakeModel,
    int? PreviousVersion,
    long? PreviousTotalPaise,
    IReadOnlyList<EstimateLineSnapshot> Lines,
    IReadOnlyList<EstimateChangeSnapshot> Changes,
    long TotalPaise,
    long ApprovedBeforePaise,
    long NeedsApprovalPaise)
{
    public const int CurrentSchemaVersion = 1;
}

public sealed record CompletionLineSnapshot(
    Guid LineId,
    JobLineKind Kind,
    string Description,
    string Unit,
    string ApprovedQuantity,
    string ActualQuantity,
    long UnitPricePaise,
    long TotalPaise);

public sealed record CompletionOtherLine(Guid LineId, JobLineKind Kind, string Description);

/// <summary>
/// Frozen completion summary (schema 1): work done at actual quantities, declined work with no charge, the final
/// total and the reason for any difference from what the customer approved. It is not a bill or a tax invoice.
/// </summary>
public sealed record CompletionContentV1(
    WorkshopReceiptSnapshot Workshop,
    string JobNumber,
    DateTimeOffset JobOpenedAt,
    string CustomerName,
    string VehicleRegistration,
    string? VehicleMakeModel,
    IReadOnlyList<CompletionLineSnapshot> Lines,
    IReadOnlyList<CompletionOtherLine> Declined,
    IReadOnlyList<CompletionOtherLine> NotDone,
    long TotalPaise,
    long ApprovedTotalPaise,
    long DifferencePaise,
    string? DifferenceReason,
    string? ExternalBillNumber,
    DateTimeOffset CompletedAt)
{
    public const int CurrentSchemaVersion = 1;
}

/// <summary>The frozen content of any document version. Exactly one part is set, matching the version's kind.</summary>
public sealed record FrozenDocumentContent(
    IntakeReceiptContentV1? Intake,
    EstimateContentV1? Estimate,
    CompletionContentV1? Completion)
{
    public string JobNumber => Intake?.JobNumber ?? Estimate?.JobNumber ?? Completion?.JobNumber ?? string.Empty;

    public IReadOnlyList<DocumentPhotoSnapshot> Photos => Intake?.Photos ?? [];

    public static FrozenDocumentContent ForIntake(IntakeReceiptContentV1 content) => new(content, null, null);

    public static FrozenDocumentContent ForEstimate(EstimateContentV1 content) => new(null, content, null);

    public static FrozenDocumentContent ForCompletion(CompletionContentV1 content) => new(null, null, content);
}
