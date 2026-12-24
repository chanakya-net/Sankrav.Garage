using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;
using Sankrav.Garage.Infrastructure.Persistence.JobBook;
using Sankrav.Garage.Infrastructure.Persistence.Workshops;
using Sankrav.Garage.Infrastructure.RateLimiting;

namespace Sankrav.Garage.Infrastructure.Persistence;

public sealed class GarageDbContext(DbContextOptions<GarageDbContext> options) : DbContext(options)
{
    public DbSet<Workshop> Workshops => Set<Workshop>();
    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();

    public DbSet<WorkshopMember> WorkshopMembers => Set<WorkshopMember>();
    public DbSet<StaffInvitation> StaffInvitations => Set<StaffInvitation>();
    public DbSet<StaffSession> StaffSessions => Set<StaffSession>();
    public DbSet<RateLimitBucketRecord> RateLimitBuckets => Set<RateLimitBucketRecord>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobIntake> JobIntakes => Set<JobIntake>();
    public DbSet<JobNote> JobNotes => Set<JobNote>();
    public DbSet<JobPhoto> JobPhotos => Set<JobPhoto>();
    public DbSet<WorkshopStorageDay> WorkshopStorageDays => Set<WorkshopStorageDay>();
    public DbSet<JobEvent> JobEvents => Set<JobEvent>();
    public DbSet<JobNumberCounterRecord> JobNumberCounters => Set<JobNumberCounterRecord>();
    public DbSet<RequestKeyRecord> RequestKeys => Set<RequestKeyRecord>();
    public DbSet<WorkshopCreationKeyRecord> WorkshopCreationKeys => Set<WorkshopCreationKeyRecord>();
    public DbSet<WorkshopDocumentSettings> WorkshopDocumentSettings => Set<WorkshopDocumentSettings>();
    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();
    public DbSet<DocumentPhoto> DocumentPhotos => Set<DocumentPhoto>();
    public DbSet<DocumentLink> DocumentLinks => Set<DocumentLink>();
    public DbSet<DocumentViewSession> DocumentViewSessions => Set<DocumentViewSession>();
    public DbSet<JobLine> JobLines => Set<JobLine>();
    public DbSet<Favourite> Favourites => Set<Favourite>();
    public DbSet<EstimateLine> EstimateLines => Set<EstimateLine>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<ApprovalViewSession> ApprovalViewSessions => Set<ApprovalViewSession>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<ApprovalLine> ApprovalLines => Set<ApprovalLine>();
    public DbSet<WorkEntry> WorkEntries => Set<WorkEntry>();
    public DbSet<StaffAlert> StaffAlerts => Set<StaffAlert>();
    public DbSet<CustomerChange> CustomerChanges => Set<CustomerChange>();
    public DbSet<DevicePushBinding> DevicePushBindings => Set<DevicePushBinding>();
    public DbSet<PushDelivery> PushDeliveries => Set<PushDelivery>();
    public DbSet<MessageTemplateRecord> MessageTemplates => Set<MessageTemplateRecord>();
    public DbSet<JobMessage> JobMessages => Set<JobMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        Identity.IdentityModel.Configure(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(GarageDbContext).Assembly);
    }
}

internal static class GarageValueConverters
{
    public static readonly ValueConverter<string, byte[]> HexToBytea = new(
        hex => Convert.FromHexString(hex),
        bytes => Convert.ToHexString(bytes));

    public static readonly ValueConverter<string?, byte[]?> NullableHexToBytea = new(
        hex => hex == null ? null : Convert.FromHexString(hex),
        bytes => bytes == null ? null : Convert.ToHexString(bytes));
}
