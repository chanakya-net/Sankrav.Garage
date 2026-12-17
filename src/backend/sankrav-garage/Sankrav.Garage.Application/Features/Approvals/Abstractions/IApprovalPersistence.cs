using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Approvals.Abstractions;

public sealed record SendApprovalInput(
    WorkshopScope Scope,
    Guid DocumentId,
    string TokenHash,
    Func<Guid, string, string, string> HashIdentity,
    DateTimeOffset Now);

public sealed record ResendApprovalInput(
    WorkshopScope Scope,
    Guid RequestId,
    string TokenHash,
    Func<Guid, string, string, string> HashIdentity,
    DateTimeOffset Now);

/// <summary>What the approval email needs. It carries no job card number and no list of work.</summary>
public sealed record ApprovalEmailContext(
    Guid WorkshopId,
    Guid RequestId,
    string TokenHash,
    string RecipientEmail,
    string WorkshopName,
    string VehicleRegistration,
    long EstimatedTotalPaise,
    DateTimeOffset LinkEndsAt,
    string TimeZone,
    string Language)
{
    public override string ToString() => nameof(ApprovalEmailContext);
}

public sealed record SentApprovalRecord(ApprovalRequestDto Request, JobWorkDto Work, ApprovalEmailContext Email);

/// <summary>The email to the staff member who sent a request, after the customer answered.</summary>
public sealed record DecisionEmailContext(
    string RecipientEmail,
    string WorkshopName,
    string JobNumber,
    int EstimateVersion,
    int ApprovedCount,
    int ItemCount,
    string CustomerComment)
{
    public override string ToString() => nameof(DecisionEmailContext);
}

public interface IApprovalPersistence
{
    Task<ErrorOr<SentApprovalRecord>> SendAsync(SendApprovalInput input, CancellationToken cancellationToken);

    Task<ErrorOr<SentApprovalRecord>> ResendAsync(ResendApprovalInput input, CancellationToken cancellationToken);

    Task<ErrorOr<JobWorkDto>> CancelAsync(
        WorkshopScope scope,
        Guid requestId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task RecordEmailResultAsync(
        Guid workshopId,
        Guid requestId,
        string expectedTokenHash,
        bool succeeded,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<PublicApprovalState> InspectAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<PublicVerifyResult> VerifyAsync(PublicVerifyInput input, CancellationToken cancellationToken);

    Task<PublicDecisionResult> DecideAsync(PublicDecisionInput input, CancellationToken cancellationToken);

    Task<int> ExpireDueAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Marks approval emails stuck in "queued" for over 20 minutes as failed and tells each sender.</summary>
    Task<int> FailStaleQueuedEmailsAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task<StaffAlertsDto> ListAlertsAsync(WorkshopScope scope, CancellationToken cancellationToken);

    Task<ErrorOr<Success>> MarkAlertReadAsync(
        WorkshopScope scope,
        Guid? alertId,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

public enum PublicApprovalStage
{
    Unavailable = 1,
    Replaced = 2,
    NeedsIdentity = 3,
    Ready = 4,
    Answered = 5,
    Locked = 6,

    /// <summary>A waiting link while the job's work is complete: the neutral page, but a verified session is kept.</summary>
    Paused = 7,
}

public sealed record PublicApprovalItem(
    Guid LineId,
    JobLineKind Kind,
    string Description,
    string Unit,
    string Quantity,
    long UnitPricePaise,
    long TotalPaise,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    ApprovalLineDecision? Decision,
    string? CustomerNote);

/// <summary>Everything the page shows after the identity check passes.</summary>
public sealed record PublicApprovalView(
    string WorkshopName,
    string WorkshopPhone,
    string JobNumber,
    string VehicleRegistration,
    string? VehicleMakeModel,
    int EstimateVersion,
    DateTimeOffset EstimateDate,
    string TimeZone,
    IReadOnlyList<PublicApprovalItem> Items,
    IReadOnlyList<PublicApprovalItem> ApprovedEarlier,
    long ApprovedBeforePaise,
    string? CustomerComment,
    DateTimeOffset? AnsweredAt);

public sealed record PublicApprovalState(
    PublicApprovalStage Stage,
    string Language,
    string? WorkshopName = null,
    PublicApprovalView? View = null)
{
    public override string ToString() => nameof(PublicApprovalState);
}

public sealed record PublicVerifyInput(
    string TokenHash,
    Func<Guid, string, bool> Verify,
    OpaqueToken CandidateSession,
    DateTimeOffset Now)
{
    public override string ToString() => nameof(PublicVerifyInput);
}

public sealed record PublicVerifyResult(
    PublicApprovalState State,
    bool WrongDetails,
    string? SessionTokenPlaintext = null,
    DateTimeOffset? SessionExpiresAt = null)
{
    public override string ToString() => nameof(PublicVerifyResult);
}

public sealed record PublicDecisionInput(
    string TokenHash,
    string? SessionHash,
    IReadOnlyList<ItemDecisionInput> Items,
    string? Comment,
    string? ClientAddress,
    string? ClientAgent,
    DateTimeOffset Now)
{
    public override string ToString() => nameof(PublicDecisionInput);
}

public enum PublicDecisionOutcome
{
    Saved = 1,
    Invalid = 2,
    AlreadyAnswered = 3,
    SessionRequired = 4,
    Unavailable = 5,
}

/// <summary>How long the customer took to answer, from the request being sent to the answer being saved.</summary>
public sealed record DecisionTiming(TimeSpan TimeToAnswer, ApprovalDecision Decision);

public sealed record PublicDecisionResult(
    PublicDecisionOutcome Outcome,
    PublicApprovalState State,
    DecisionEmailContext? SenderEmail = null,
    DecisionTiming? Timing = null)
{
    public override string ToString() => nameof(PublicDecisionResult);
}
