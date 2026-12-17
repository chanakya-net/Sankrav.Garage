using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>Who said what about one item: approve or decline, with the quantity and price as quoted.</summary>
public sealed record ApprovalItemDecision(
    Guid JobLineId,
    ApprovalLineDecision Decision,
    decimal Quantity,
    long UnitPricePaise,
    string WordingHash,
    string? CustomerNote);

public sealed record ApprovalCreateInput(
    Guid WorkshopId,
    Guid JobId,
    Guid DocumentId,
    Guid? RequestId,
    string ApprovedByName,
    ApprovalMethod Method,
    string? CustomerComment,
    string? EvidenceNote,
    Guid? RecordedBy);

public sealed record ApprovalEvidence(string? RecipientEmail, string? ClientAddress, string? ClientAgent, ApprovalConcern Concern);

/// <summary>
/// The answer to one estimate version, item by item. Online answers carry the customer's own comment and the
/// address and browser they came from. Staff record answers given by phone, in person or by message. Approvals and
/// their lines are insert-only: a customer who changes their mind calls the garage and staff make a new version.
/// </summary>
public sealed class Approval
{
    public const int CommentMinLength = 5;
    public const int CommentMaxLength = 500;
    public const int NoteMaxLength = 200;

    /// <summary>Staff's note of the evidence (who called, which message). Same column size as a customer's item note.</summary>
    public const int EvidenceNoteMaxLength = 200;
    public const int NameMaxLength = 160;
    public const int ClientAgentMaxLength = 256;

    private Approval()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public Guid DocumentId { get; private set; }
    public Guid? RequestId { get; private set; }
    public ApprovalDecision Decision { get; private set; }
    public string ApprovedByName { get; private set; } = string.Empty;
    public ApprovalMethod Method { get; private set; }
    public string? CustomerComment { get; private set; }
    public string? EvidenceNote { get; private set; }
    public string? RecipientEmail { get; private set; }
    public string? ClientAddress { get; private set; }
    public string? ClientAgent { get; private set; }
    public ApprovalConcern Concern { get; private set; }
    public Guid? RecordedBy { get; private set; }
    public DateTimeOffset At { get; private set; }

    public static ErrorOr<(Approval Approval, List<ApprovalLine> Lines)> Create(
        ApprovalCreateInput input,
        IReadOnlyList<ApprovalItemDecision> items,
        ApprovalEvidence evidence,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(evidence);
        var checkedInput = Validate(input, items);
        if (checkedInput.IsError)
        {
            return checkedInput.Errors;
        }

        var approval = new Approval
        {
            Id = Guid.NewGuid(),
            WorkshopId = input.WorkshopId,
            JobId = input.JobId,
            DocumentId = input.DocumentId,
            RequestId = input.RequestId,
            Decision = Summarize(items),
            ApprovedByName = input.ApprovedByName.Trim(),
            Method = input.Method,
            CustomerComment = TrimToNull(input.CustomerComment),
            EvidenceNote = TrimToNull(input.EvidenceNote),
            RecipientEmail = evidence.RecipientEmail,
            ClientAddress = evidence.ClientAddress,
            ClientAgent = Truncate(evidence.ClientAgent, ClientAgentMaxLength),
            Concern = evidence.Concern,
            RecordedBy = input.RecordedBy,
            At = now,
        };
        var lines = items.Select(i => ApprovalLine.Create(approval, i)).ToList();
        return (approval, lines);
    }

    public static ApprovalDecision Summarize(IReadOnlyCollection<ApprovalItemDecision> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var approved = items.Count(i => i.Decision == ApprovalLineDecision.Approved);
        return approved == items.Count ? ApprovalDecision.Approved
            : approved == 0 ? ApprovalDecision.Declined
            : ApprovalDecision.PartlyApproved;
    }

    private static ErrorOr<Success> Validate(ApprovalCreateInput input, IReadOnlyList<ApprovalItemDecision> items)
    {
        var distinct = items.Select(i => i.JobLineId).Distinct().Count();
        if (items.Count == 0 || items.Any(i => !Enum.IsDefined(i.Decision)) || distinct != items.Count)
        {
            return GarageErrors.Approval.DecisionIncomplete;
        }

        if (items.Any(i => i.CustomerNote is { Length: > NoteMaxLength }))
        {
            return GarageErrors.Approval.InvalidComment;
        }

        var comment = TrimToNull(input.CustomerComment);
        if (input.Method == ApprovalMethod.OnlineLink && comment is not { Length: >= CommentMinLength and <= CommentMaxLength })
        {
            return GarageErrors.Approval.InvalidComment;
        }

        if (comment is { Length: > CommentMaxLength })
        {
            return GarageErrors.Approval.InvalidComment;
        }

        if (TrimToNull(input.EvidenceNote) is { Length: > EvidenceNoteMaxLength })
        {
            return GarageErrors.Approval.InvalidEvidenceNote;
        }

        var name = input.ApprovedByName?.Trim() ?? string.Empty;
        return name.Length is 0 or > NameMaxLength ? GarageErrors.Approval.InvalidApprover : Result.Success;
    }

    private static string? TrimToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}

/// <summary>One item's decision inside an approval, with the quantity and price the customer saw.</summary>
public sealed class ApprovalLine
{
    private ApprovalLine()
    {
    }

    public Guid WorkshopId { get; private set; }
    public Guid ApprovalId { get; private set; }
    public Guid JobLineId { get; private set; }
    public ApprovalLineDecision Decision { get; private set; }
    public decimal Quantity { get; private set; }
    public long UnitPricePaise { get; private set; }
    public string WordingHash { get; private set; } = string.Empty;
    public string? CustomerNote { get; private set; }

    internal static ApprovalLine Create(Approval approval, ApprovalItemDecision item) =>
        new()
        {
            WorkshopId = approval.WorkshopId,
            ApprovalId = approval.Id,
            JobLineId = item.JobLineId,
            Decision = item.Decision,
            Quantity = item.Quantity,
            UnitPricePaise = item.UnitPricePaise,
            WordingHash = item.WordingHash,
            CustomerNote = string.IsNullOrWhiteSpace(item.CustomerNote) ? null : item.CustomerNote.Trim(),
        };
}
