namespace Sankrav.Garage.Infrastructure.Persistence.Workshops;

/// <summary>
/// A create-workshop request key. It belongs to the signed-in user who sent it (no workshop exists yet when it is
/// claimed), so the table is scoped by <c>staff_user_id</c> under FORCE ROW LEVEL SECURITY and is insert-only.
/// </summary>
public sealed class WorkshopCreationKeyRecord
{
    public Guid StaffUserId { get; set; }
    public Guid Key { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public Guid WorkshopId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
