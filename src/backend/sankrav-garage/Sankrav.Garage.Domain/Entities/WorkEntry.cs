using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Domain.Entities;

public sealed record WorkEntryInput(Guid Id, Guid JobLineId, decimal Quantity, WorkEntryKind Kind, string? Reason);

/// <summary>
/// What was actually used or done on a line. Entries are added, never edited: a mistake is fixed with a correction
/// entry and a reason. The ID is made on the phone, so a retry after a lost reply saves the entry once.
/// The shape (ID, line, quantity, kind, person, reason) is what stage 9 needs for stock.
/// </summary>
public sealed class WorkEntry
{
    public const int ReasonMinLength = 3;
    public const int ReasonMaxLength = 300;

    private WorkEntry()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public Guid JobLineId { get; private set; }
    public decimal Quantity { get; private set; }
    public WorkEntryKind Kind { get; private set; }
    public string? Reason { get; private set; }
    public Guid MemberId { get; private set; }
    public bool OnDeclinedLine { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static ErrorOr<WorkEntry> Create(JobLine line, WorkEntryInput input, Guid memberId, bool onDeclinedLine, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(input);
        var reason = string.IsNullOrWhiteSpace(input.Reason) ? null : input.Reason.Trim();
        var valid = input.Id != Guid.Empty && input.Kind switch
        {
            WorkEntryKind.Used => MoneyMath.IsValidQuantity(input.Quantity) && (reason is null || reason.Length <= ReasonMaxLength),
            WorkEntryKind.Correction => MoneyMath.IsValidCorrection(input.Quantity)
                && reason is { Length: >= ReasonMinLength and <= ReasonMaxLength },
            _ => false,
        };
        if (!valid)
        {
            return GarageErrors.Work.InvalidEntry;
        }

        return new WorkEntry
        {
            Id = input.Id,
            WorkshopId = line.WorkshopId,
            JobId = line.JobId,
            JobLineId = line.Id,
            Quantity = input.Quantity,
            Kind = input.Kind,
            Reason = reason,
            MemberId = memberId,
            OnDeclinedLine = onDeclinedLine,
            CreatedAt = now,
        };
    }

    public bool HasSameContent(WorkEntryInput input, Guid memberId)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = string.IsNullOrWhiteSpace(input.Reason) ? null : input.Reason.Trim();
        return JobLineId == input.JobLineId && Quantity == input.Quantity && Kind == input.Kind
            && string.Equals(Reason, reason, StringComparison.Ordinal) && MemberId == memberId;
    }
}
