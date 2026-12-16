namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// Photo storage added and deleted per workshop per UTC day, for pricing (stage 6). Rows are written by
/// SQL upserts inside the same workshop transaction as the photo change, so they cannot drift from it.
/// Storage in use = sum of added minus sum of deleted.
/// </summary>
public sealed class WorkshopStorageDay
{
    private WorkshopStorageDay()
    {
    }

    public Guid WorkshopId { get; private set; }
    public DateOnly Day { get; private set; }
    public int PhotosAdded { get; private set; }
    public long BytesAdded { get; private set; }
    public int PhotosDeleted { get; private set; }
    public long BytesDeleted { get; private set; }
}
