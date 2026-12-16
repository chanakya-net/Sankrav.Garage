using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Infrastructure.RateLimiting;

namespace Sankrav.Garage.Infrastructure.Persistence;

public sealed class GarageDbContext(DbContextOptions<GarageDbContext> options) : DbContext(options)
{
    public DbSet<Workshop> Workshops => Set<Workshop>();
    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();
    public DbSet<AuthVerificationCode> AuthVerificationCodes => Set<AuthVerificationCode>();
    public DbSet<WorkshopMember> WorkshopMembers => Set<WorkshopMember>();
    public DbSet<StaffInvitation> StaffInvitations => Set<StaffInvitation>();
    public DbSet<StaffSession> StaffSessions => Set<StaffSession>();
    public DbSet<RateLimitBucketRecord> RateLimitBuckets => Set<RateLimitBucketRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(GarageDbContext).Assembly);
    }
}

internal static class GarageValueConverters
{
    public static readonly ValueConverter<string, byte[]> HexToBytea = new(
        hex => Convert.FromHexString(hex),
        bytes => Convert.ToHexString(bytes));
}
