namespace Sankrav.Garage.Infrastructure.Persistence.JobBook;

/// <summary>Per-workshop job number counter. Numbers are unique within one workshop only.</summary>
public sealed class JobNumberCounterRecord
{
    public Guid WorkshopId { get; set; }
    public long LastValue { get; set; }
}

/// <summary>
/// A request key made on the phone, the hash of the request content, and the ID of the stored result.
/// </summary>
public sealed class RequestKeyRecord
{
    public Guid WorkshopId { get; set; }
    public string Scope { get; set; } = string.Empty;
    public Guid Key { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public Guid ResultId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
