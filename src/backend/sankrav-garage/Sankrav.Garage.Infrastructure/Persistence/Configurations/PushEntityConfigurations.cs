using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal sealed class DevicePushBindingConfiguration : IEntityTypeConfiguration<DevicePushBinding>
{
    public void Configure(EntityTypeBuilder<DevicePushBinding> builder)
    {
        builder.ToTable("device_push_tokens");
        builder.HasKey(b => b.BindingId);
        builder.Property(b => b.BindingId).ValueGeneratedNever();
        builder.Property(b => b.Token).HasMaxLength(DevicePushBinding.TokenMaxLength).IsRequired();
        builder.Property(b => b.TokenHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(b => b.Platform).HasMaxLength(16).IsRequired();
        builder.Property(b => b.CreatedAt).IsRequired();
        builder.Property(b => b.UpdatedAt).IsRequired();

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(b => new { b.WorkshopId, b.MemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_device_push_tokens_member")
            .OnDelete(DeleteBehavior.Cascade);

        // One binding per installation and one per token, across all workshops: the unique indexes are global even
        // though row-level security hides other workshops' rows.
        builder.HasIndex(b => b.InstallationId).IsUnique().HasDatabaseName("ux_device_push_tokens_installation");
        builder.HasIndex(b => b.TokenHash).IsUnique().HasDatabaseName("ux_device_push_tokens_token_hash");
        builder.HasIndex(b => new { b.WorkshopId, b.MemberId }).HasDatabaseName("ix_device_push_tokens_workshop_member");
        builder.HasIndex(b => b.SessionFamilyId).HasDatabaseName("ix_device_push_tokens_session_family");
        builder.HasIndex(b => b.StaffUserId).HasDatabaseName("ix_device_push_tokens_staff_user");
    }
}

internal sealed class PushDeliveryConfiguration : IEntityTypeConfiguration<PushDelivery>
{
    public void Configure(EntityTypeBuilder<PushDelivery> builder)
    {
        builder.ToTable("push_deliveries");

        // The dedupe key: one push per (alert, binding); the alert names its one recipient.
        builder.HasKey(d => new { d.WorkshopId, d.AlertId, d.BindingId });
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(d => d.Outcome).HasMaxLength(PushDelivery.OutcomeMaxLength);
        builder.Property(d => d.NextAttemptAt).IsRequired();
        builder.Property(d => d.CreatedAt).IsRequired();
        builder.Property(d => d.UpdatedAt).IsRequired();

        // Composite, like every other tenant child: a delivery can only point at an alert of its own workshop.
        builder.HasOne<StaffAlert>()
            .WithMany()
            .HasForeignKey(d => new { d.WorkshopId, d.AlertId })
            .HasPrincipalKey(a => new { a.WorkshopId, a.Id })
            .HasConstraintName("fk_push_deliveries_staff_alerts")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(d => new { d.WorkshopId, d.NextAttemptAt })
            .HasFilter("status = 'Pending'")
            .HasDatabaseName("ix_push_deliveries_due");

        // The dispatcher's sweep of claims abandoned mid-send (see PushDispatchStore.SendingLease).
        builder.HasIndex(d => new { d.WorkshopId, d.UpdatedAt })
            .HasFilter("status = 'Sending'")
            .HasDatabaseName("ix_push_deliveries_sending");
    }
}
