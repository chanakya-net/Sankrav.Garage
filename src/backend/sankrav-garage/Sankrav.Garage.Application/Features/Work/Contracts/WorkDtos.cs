using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Work.Contracts;

/// <summary>
/// The customer's latest answer on a line. Mechanics always see the decision, note and comment on their lines,
/// even when prices are hidden from them.
/// </summary>
public sealed record LineDecisionDto(
    ApprovalLineDecision Decision,
    string Quantity,
    long? UnitPricePaise,
    string? CustomerNote,
    string? CustomerComment,
    ApprovalMethod Method,
    int? EstimateVersion,
    DateTimeOffset At);

public sealed record WorkEntryDto(
    Guid Id,
    Guid LineId,
    string Quantity,
    WorkEntryKind Kind,
    string? Reason,
    bool OnDeclinedLine,
    Guid MemberId,
    string MemberName,
    DateTimeOffset CreatedAt);

/// <summary>A job line with its coverage. Quantities are text; prices are whole paise and null when hidden.</summary>
public sealed record JobLineDto(
    Guid Id,
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    string PlannedQuantity,
    long? UnitPricePaise,
    long? PlannedTotalPaise,
    bool IsPriced,
    string UsedQuantity,
    LineApprovalStatus Status,
    LineApprovalNeed Need,
    JobLineAttention Attention,
    LineDecisionDto? Decision,
    Guid ProposedBy,
    string ProposedByName,
    Guid? FavouriteId,
    IReadOnlyList<WorkEntryDto> Entries,
    DateTimeOffset UpdatedAt);

public sealed record EstimateSummaryDto(
    Guid DocumentId,
    int Version,
    long? TotalPaise,
    long? NeedsApprovalPaise,
    int NeedsApprovalCount,
    ApprovalDecision? Decision,
    DateTimeOffset CreatedAt,
    string CreatedByName,
    IReadOnlyList<Guid> ApprovalLineIds);

public sealed record ApprovalRequestDto(
    Guid Id,
    Guid DocumentId,
    int EstimateVersion,
    ApprovalRequestStatus Status,
    string RecipientEmailMasked,
    DocumentCodeEmailStatus EmailStatus,
    DateTimeOffset SentAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? FirstOpenedAt,
    int FailedIdentityChecks,
    Guid SentBy,
    string SentByName,
    bool SenderChangedContact,
    bool CanResend,
    bool CanCancel);

public sealed record ApprovalLineDto(
    Guid JobLineId,
    string Description,
    ApprovalLineDecision Decision,
    string Quantity,
    long? UnitPricePaise,
    string? CustomerNote);

public sealed record ApprovalDto(
    Guid Id,
    Guid DocumentId,
    int EstimateVersion,
    ApprovalDecision Decision,
    ApprovalMethod Method,
    string ApprovedByName,
    string? CustomerComment,
    string? EvidenceNote,
    string? RecipientEmailMasked,
    ApprovalConcern Concern,
    string? RecordedByName,
    DateTimeOffset At,
    IReadOnlyList<ApprovalLineDto> Lines);

public sealed record HandoverDto(
    DateTimeOffset? CompletedAt,
    DateTimeOffset? DeliveredAt,
    string? ExternalBillNumber,
    string? DifferenceReason,
    Guid? LatestCompletionDocumentId,
    int? LatestCompletionVersion,
    long? CompletionTotalPaise);

/// <summary>What the staff can do now, worked out on the server from role, assignment and settings.</summary>
public sealed record WorkPermissionsDto(
    bool CanEditLines,
    bool CanSeePrices,
    bool CanSetPrices,
    bool CanSendForApproval,
    bool CanRecordApproval,
    bool CanCompleteAndDeliver,
    bool CanEditCustomer);

/// <summary>Everything the Work tab shows for one job. Every line, estimate, request and approval write returns it.</summary>
public sealed record JobWorkDto(
    Guid JobId,
    string JobNumber,
    int Revision,
    JobWorkStatus WorkStatus,
    JobApprovalState ApprovalState,
    string TimeZone,
    WorkPermissionsDto Permissions,
    bool CustomerHasEmail,
    bool CustomerGetsWhatsApp,
    bool CustomerPhoneUsable,
    long? PlannedTotalPaise,
    long? ApprovedTotalPaise,
    long? ActualTotalPaise,
    IReadOnlyList<JobLineDto> Lines,
    IReadOnlyList<EstimateSummaryDto> Estimates,
    ApprovalRequestDto? OpenRequest,
    IReadOnlyList<ApprovalRequestDto> Requests,
    IReadOnlyList<ApprovalDto> Approvals,
    HandoverDto Handover);

public sealed record FavouriteDto(
    Guid Id,
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    long? UnitPricePaise);

public sealed record WorkSettingsDto(int ApprovalLinkDays, bool HidePricesFromMechanics);

public sealed record StaffAlertDto(
    Guid Id,
    Guid JobId,
    string JobNumber,
    string Registration,
    StaffAlertKind Kind,
    int? ApprovedCount,
    int? DeclinedCount,
    string? CustomerComment,
    int? EstimateVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);

public sealed record StaffAlertsDto(int UnreadCount, IReadOnlyList<StaffAlertDto> Alerts);
