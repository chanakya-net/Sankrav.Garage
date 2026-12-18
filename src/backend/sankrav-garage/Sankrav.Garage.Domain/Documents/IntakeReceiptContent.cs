using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Documents;

/// <summary>
/// Explicit allowlisted frozen workshop details shown on a customer document.
/// Never carries staff phone numbers, member IDs or internal workshop configuration.
/// </summary>
public sealed record WorkshopReceiptSnapshot(
    string Name,
    string Phone,
    string Address,
    string TimeZone);

/// <summary>
/// Explicit allowlisted photo entry in a frozen customer document.
/// Never carries GPS coordinates, uploader identity or internal storage metadata.
/// </summary>
public sealed record DocumentPhotoSnapshot(
    Guid SourcePhotoId,
    PhotoKind Kind,
    DateTimeOffset TakenAt,
    int Width,
    int Height);

/// <summary>
/// Explicit allowlisted frozen content for a vehicle intake receipt (schema version 1).
/// Never carries internal notes, unchosen photos, staff phone numbers, cost, margin or customer email.
/// </summary>
public sealed record IntakeReceiptContentV1(
    WorkshopReceiptSnapshot Workshop,
    string JobNumber,
    DateTimeOffset JobOpenedAt,
    DateOnly? ExpectedHandover,
    string CustomerName,
    string CustomerPhone,
    string VehicleRegistration,
    string? VehicleMakeModel,
    int? OdometerKm,
    int? FuelLevel,
    string? Complaint,
    string? RequestedWork,
    string? Belongings,
    string? ExistingDamage,
    IReadOnlyList<DocumentPhotoSnapshot> Photos,
    long? RoughEstimatePaise = null)
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// Builds the frozen intake receipt by picking each allowlisted field one by one.
    /// </summary>
    public static IntakeReceiptContentV1 Build(
        Workshop workshop,
        Job job,
        JobIntake intake,
        IReadOnlyList<JobPhoto> chosenPhotos)
    {
        ArgumentNullException.ThrowIfNull(workshop);
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(intake);
        ArgumentNullException.ThrowIfNull(chosenPhotos);

        var workshopSnapshot = new WorkshopReceiptSnapshot(
            workshop.Name,
            workshop.Phone,
            workshop.Address,
            workshop.TimeZone);

        var photoSnapshots = chosenPhotos
            .Select(p => new DocumentPhotoSnapshot(p.Id, p.Kind, p.TakenAt, p.Width, p.Height))
            .ToArray();

        return new IntakeReceiptContentV1(
            workshopSnapshot,
            job.JobNumber,
            job.OpenedAt,
            job.ExpectedHandover,
            job.CustomerNameAtIntake,
            job.CustomerPhoneAtIntake,
            job.RegistrationAtIntake,
            job.MakeModelAtIntake,
            intake.OdometerKm,
            intake.FuelLevel,
            intake.Complaint,
            intake.RequestedWork,
            intake.Belongings,
            intake.ExistingDamage,
            photoSnapshots,
            intake.RoughEstimatePaise);
    }
}
