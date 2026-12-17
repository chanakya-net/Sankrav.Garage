using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// A saved part or labour with a price and optional default wording. Using a favourite copies it onto the
/// job line, so editing the favourite later never changes an old job.
/// </summary>
public sealed class Favourite
{
    private Favourite()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public JobLineKind Kind { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public string? ReasonNeeded { get; private set; }
    public string? ImpactIfNotDone { get; private set; }
    public string Unit { get; private set; } = string.Empty;
    public long UnitPricePaise { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? RemovedAt { get; private set; }

    public static ErrorOr<Favourite> Create(Guid workshopId, JobLineInput input, Guid memberId, DateTimeOffset now)
    {
        var normalized = Validate(input);
        if (normalized.IsError)
        {
            return normalized.Errors;
        }

        var value = normalized.Value;
        return new Favourite
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            Kind = value.Kind,
            Description = value.Description,
            ReasonNeeded = value.ReasonNeeded,
            ImpactIfNotDone = value.ImpactIfNotDone,
            Unit = value.Unit,
            UnitPricePaise = value.UnitPricePaise!.Value,
            CreatedBy = memberId,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public ErrorOr<Success> Update(JobLineInput input, DateTimeOffset now)
    {
        var normalized = Validate(input);
        if (normalized.IsError)
        {
            return normalized.Errors;
        }

        var value = normalized.Value;
        Kind = value.Kind;
        Description = value.Description;
        ReasonNeeded = value.ReasonNeeded;
        ImpactIfNotDone = value.ImpactIfNotDone;
        Unit = value.Unit;
        UnitPricePaise = value.UnitPricePaise!.Value;
        UpdatedAt = now;
        return Result.Success;
    }

    public void Remove(DateTimeOffset now)
    {
        RemovedAt ??= now;
        UpdatedAt = now;
    }

    /// <summary>The line a favourite becomes: its own wording, unless staff typed their own for this car.</summary>
    public JobLineInput ToLineInput(decimal quantity, string? reason, string? impact) =>
        new(
            Kind,
            Description,
            string.IsNullOrWhiteSpace(reason) ? ReasonNeeded : reason,
            string.IsNullOrWhiteSpace(impact) ? ImpactIfNotDone : impact,
            Unit,
            quantity,
            UnitPricePaise);

    private static ErrorOr<JobLineInput> Validate(JobLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.UnitPricePaise is null)
        {
            return GarageErrors.Line.InvalidPrice;
        }

        // A favourite carries a default quantity of one; the quantity is chosen when it is used.
        return JobLine.Normalize(input with { PlannedQuantity = 1 });
    }
}
