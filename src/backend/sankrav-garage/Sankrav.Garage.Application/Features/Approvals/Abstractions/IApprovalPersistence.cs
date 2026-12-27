using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals.Messages;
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

/// <summary>
/// What the approval email needs. Without an email address the link goes only by WhatsApp. It carries no job card
/// number and no list of work.
/// </summary>
public sealed record ApprovalEmailContext(
    Guid WorkshopId,
    Guid RequestId,
    string TokenHash,
    string? RecipientEmail,
    string WorkshopName,
    string VehicleRegistration,
    long EstimatedTotalPaise,
    DateTimeOffset LinkEndsAt,
    string TimeZone)
{
    public override string ToString() => nameof(ApprovalEmailContext);
}

/// <summary>What to send. Email is null when the customer already has an open link for the estimate, so nothing is sent.</summary>
public sealed record SentApprovalRecord(JobWorkDto Work, ApprovalEmailContext? Email)
{
    /// <summary>Null when the link goes by email.</summary>
    public ApprovalMessageTarget? WhatsApp { get; init; }
}

public enum ApprovalLinkState
{
    Current = 1,

    /// <summary>The request was answered, cancelled, replaced or sent again with another link.</summary>
    Superseded = 2,

    /// <summary>
    /// The customer no longer agrees to messages, has another number or email address, or could not open the link now.
    /// </summary>
    ContactChanged = 3,
}

/// <summary>A link that is about to go to a customer, with the answer and the number it relies on.</summary>
public sealed record ApprovalLinkCheck(Guid WorkshopId, Guid RequestId, string TokenHash, string ConsentReference, string PhoneNumber)
{
    public override string ToString() => nameof(ApprovalLinkCheck);
}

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

    /// <summary>Asked before every attempt: the job or the customer may have changed since the link was queued.</summary>
    Task<ApprovalLinkState> CheckLinkAsync(ApprovalLinkCheck link, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The same question for a link that goes to an email address.</summary>
    Task<ApprovalLinkState> CheckEmailLinkAsync(
        Guid workshopId,
        Guid requestId,
        string expectedTokenHash,
        string address,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>WhatsApp did not take the link. True when the same link may now go to the customer's email address.</summary>
    Task<bool> FallBackToEmailAsync(
        Guid workshopId,
        Guid requestId,
        string expectedTokenHash,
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
