using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>What staff type for a part or labour line. A null price leaves the line for an adviser to price.</summary>
public sealed record JobLineInput(
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    decimal PlannedQuantity,
    long? UnitPricePaise);

/// <summary>
/// A typed part or labour line on a job. Parts bought from another shop are typed like any other: there is
/// no stock lookup. A removed line stays for the history and is left out of estimates.
/// </summary>
public sealed class JobLine
{
    public const int DescriptionMaxLength = 200;
    public const int ReasonMinLength = 10;
    public const int ReasonMaxLength = 500;
    public const int UnitMaxLength = 16;

    private JobLine()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public JobLineKind Kind { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public string? ReasonNeeded { get; private set; }
    public string? ImpactIfNotDone { get; private set; }
    public string Unit { get; private set; } = string.Empty;
    public decimal PlannedQuantity { get; private set; }
    public long? UnitPricePaise { get; private set; }
    public Guid ProposedBy { get; private set; }
    public Guid? FavouriteId { get; private set; }
    public JobLineAttention Attention { get; private set; }
    public int SortOrder { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? RemovedAt { get; private set; }

    public bool IsRemoved => RemovedAt is not null;

    /// <summary>A short hash of the wording the customer reads, so a declined line reworded later is asked again.</summary>
    public string WordingHash => ComputeWordingHash(Description, ReasonNeeded, ImpactIfNotDone);

    public static ErrorOr<JobLine> Create(Job job, JobLineInput input, Guid memberId, int sortOrder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        var normalized = Normalize(input);
        if (normalized.IsError)
        {
            return normalized.Errors;
        }

        var value = normalized.Value;
        return new JobLine
        {
            Id = Guid.NewGuid(),
            WorkshopId = job.WorkshopId,
            JobId = job.Id,
            Kind = value.Kind,
            Description = value.Description,
            ReasonNeeded = value.ReasonNeeded,
            ImpactIfNotDone = value.ImpactIfNotDone,
            Unit = value.Unit,
            PlannedQuantity = value.PlannedQuantity,
            UnitPricePaise = value.UnitPricePaise,
            ProposedBy = memberId,
            SortOrder = sortOrder,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public void LinkFavourite(Guid favouriteId) => FavouriteId = favouriteId;

    public ErrorOr<List<JobFieldChange>> Update(JobLineInput input, DateTimeOffset now)
    {
        var normalized = Normalize(input);
        if (normalized.IsError)
        {
            return normalized.Errors;
        }

        var value = normalized.Value;
        var changes = new List<JobFieldChange>();
        JobFieldChange.Track(changes, "kind", Kind.ToString(), value.Kind.ToString());
        JobFieldChange.Track(changes, "description", Description, value.Description);
        JobFieldChange.Track(changes, "reasonNeeded", ReasonNeeded, value.ReasonNeeded);
        JobFieldChange.Track(changes, "impactIfNotDone", ImpactIfNotDone, value.ImpactIfNotDone);
        JobFieldChange.Track(changes, "unit", Unit, value.Unit);
        var quantityBefore = MoneyMath.FormatQuantity(PlannedQuantity);
        JobFieldChange.Track(changes, "quantity", quantityBefore, MoneyMath.FormatQuantity(value.PlannedQuantity));
        JobFieldChange.Track(changes, "unitPricePaise", UnitPricePaise, value.UnitPricePaise);
        Kind = value.Kind;
        Description = value.Description;
        ReasonNeeded = value.ReasonNeeded;
        ImpactIfNotDone = value.ImpactIfNotDone;
        Unit = value.Unit;
        PlannedQuantity = value.PlannedQuantity;
        UnitPricePaise = value.UnitPricePaise;
        if (changes.Count > 0)
        {
            UpdatedAt = now;
        }

        return changes;
    }

    public void Remove(DateTimeOffset now)
    {
        RemovedAt ??= now;
        UpdatedAt = now;
    }

    public bool SetAttention(JobLineAttention attention)
    {
        if (Attention == attention)
        {
            return false;
        }

        Attention = attention;
        return true;
    }

    public static string ComputeWordingHash(string description, string? reason, string? impact)
    {
        ArgumentNullException.ThrowIfNull(description);
        var payload = $"{description.Length}:{description}|{reason?.Length}:{reason}|{impact?.Length}:{impact}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..32];
    }

    public static ErrorOr<JobLineInput> Normalize(JobLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var description = input.Description?.Trim() ?? string.Empty;
        var unit = input.Unit?.Trim() ?? string.Empty;
        var reason = TrimToNull(input.ReasonNeeded);
        var impact = TrimToNull(input.ImpactIfNotDone);
        if (!Enum.IsDefined(input.Kind) || description.Length is 0 or > DescriptionMaxLength)
        {
            return GarageErrors.Line.InvalidDescription;
        }

        if (!IsValidReason(reason) || !IsValidReason(impact))
        {
            return GarageErrors.Line.InvalidReason;
        }

        if (unit.Length is 0 or > UnitMaxLength)
        {
            return GarageErrors.Line.InvalidUnit;
        }

        if (!MoneyMath.IsValidQuantity(input.PlannedQuantity))
        {
            return GarageErrors.Line.InvalidQuantity;
        }

        if (input.UnitPricePaise is { } price && !MoneyMath.IsValidUnitPrice(price))
        {
            return GarageErrors.Line.InvalidPrice;
        }

        return new JobLineInput(input.Kind, description, reason, impact, unit, input.PlannedQuantity, input.UnitPricePaise);
    }

    public static bool IsValidReason(string? text) =>
        text is null || text.Length is >= ReasonMinLength and <= ReasonMaxLength;

    /// <summary>Both texts present and in range: required on every line that needs the customer's approval.</summary>
    public static bool HasReasons(string? reason, string? impact) =>
        reason is not null && impact is not null && IsValidReason(reason) && IsValidReason(impact);

    private static string? TrimToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
