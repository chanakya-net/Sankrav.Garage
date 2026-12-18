using System.Text.Json.Serialization;
using ErrorOr;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// New jobs require a rough estimate. Earlier records and subsequent edits may omit it.
/// Fuel level uses nine gauge steps: 0 is empty and 8 is full.
/// </summary>
public sealed record JobIntakeDetails(
    int? OdometerKm,
    int? FuelLevel,
    string? Complaint,
    string? RequestedWork,
    string? Belongings,
    string? ExistingDamage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? RoughEstimatePaise = null)
{
    public const int MaxFuelLevel = 8;
    public const int MaxOdometerKm = 9_999_999;
    public const int TextMaxLength = 2000;

    public static JobIntakeDetails Empty { get; } = new(null, null, null, null, null, null);

    public ErrorOr<JobIntakeDetails> Normalize()
    {
        if (OdometerKm is < 0 or > MaxOdometerKm || FuelLevel is < 0 or > MaxFuelLevel)
        {
            return GarageErrors.Job.InvalidIntake;
        }

        if (RoughEstimatePaise is { } amount && !MoneyMath.IsValidUnitPrice(amount))
        {
            return GarageErrors.Job.InvalidIntake;
        }

        string?[] texts = [Complaint, RequestedWork, Belongings, ExistingDamage];
        if (texts.Any(t => t is not null && t.Trim().Length > TextMaxLength))
        {
            return GarageErrors.Job.InvalidIntake;
        }

        return new JobIntakeDetails(
            OdometerKm,
            FuelLevel,
            ContactNormalization.TrimToNull(Complaint),
            ContactNormalization.TrimToNull(RequestedWork),
            ContactNormalization.TrimToNull(Belongings),
            ContactNormalization.TrimToNull(ExistingDamage),
            RoughEstimatePaise);
    }
}

public sealed class JobIntake
{
    private JobIntake()
    {
    }

    public Guid JobId { get; private set; }
    public Guid WorkshopId { get; private set; }
    public int? OdometerKm { get; private set; }
    public int? FuelLevel { get; private set; }
    public string? Complaint { get; private set; }
    public string? RequestedWork { get; private set; }
    public string? Belongings { get; private set; }
    public string? ExistingDamage { get; private set; }

    // Opening snapshot only. Later intake edits and work lines never change this amount.
    public long? RoughEstimatePaise { get; private set; }

    public JobIntakeDetails Details =>
        new(OdometerKm, FuelLevel, Complaint, RequestedWork, Belongings, ExistingDamage, RoughEstimatePaise);

    internal static JobIntake Create(Guid jobId, Guid workshopId, JobIntakeDetails details) =>
        new()
        {
            JobId = jobId,
            WorkshopId = workshopId,
            OdometerKm = details.OdometerKm,
            FuelLevel = details.FuelLevel,
            Complaint = details.Complaint,
            RequestedWork = details.RequestedWork,
            Belongings = details.Belongings,
            ExistingDamage = details.ExistingDamage,
            RoughEstimatePaise = details.RoughEstimatePaise,
        };

    internal List<JobFieldChange> Apply(JobIntakeDetails details)
    {
        var changes = new List<JobFieldChange>();
        JobFieldChange.Track(changes, "odometerKm", OdometerKm, details.OdometerKm);
        JobFieldChange.Track(changes, "fuelLevel", FuelLevel, details.FuelLevel);
        JobFieldChange.Track(changes, "complaint", Complaint, details.Complaint);
        JobFieldChange.Track(changes, "requestedWork", RequestedWork, details.RequestedWork);
        JobFieldChange.Track(changes, "belongings", Belongings, details.Belongings);
        JobFieldChange.Track(changes, "existingDamage", ExistingDamage, details.ExistingDamage);

        OdometerKm = details.OdometerKm;
        FuelLevel = details.FuelLevel;
        Complaint = details.Complaint;
        RequestedWork = details.RequestedWork;
        Belongings = details.Belongings;
        ExistingDamage = details.ExistingDamage;
        return changes;
    }
}
