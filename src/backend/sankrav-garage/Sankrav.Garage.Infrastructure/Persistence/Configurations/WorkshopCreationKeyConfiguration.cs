using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Infrastructure.Persistence.Workshops;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal sealed class WorkshopCreationKeyConfiguration : IEntityTypeConfiguration<WorkshopCreationKeyRecord>
{
    public void Configure(EntityTypeBuilder<WorkshopCreationKeyRecord> builder)
    {
        builder.ToTable("workshop_creation_keys");

        // The primary key is the claim: one workshop per (user, key), and it leads with staff_user_id for RLS.
        builder.HasKey(k => new { k.StaffUserId, k.Key });
        builder.Property(k => k.ContentHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(k => k.WorkshopId).IsRequired();
        builder.Property(k => k.CreatedAt).IsRequired();
        builder.HasIndex(k => k.WorkshopId);
        builder.HasOne<StaffUser>().WithMany().HasForeignKey(k => k.StaffUserId).OnDelete(DeleteBehavior.Cascade);

        // The migration makes this constraint DEFERRABLE INITIALLY DEFERRED: the key is claimed before the workshop
        // row is inserted in the same transaction, so a duplicate request stops before it writes anything else.
        builder.HasOne<Workshop>().WithMany().HasForeignKey(k => k.WorkshopId).OnDelete(DeleteBehavior.Cascade);
    }
}
