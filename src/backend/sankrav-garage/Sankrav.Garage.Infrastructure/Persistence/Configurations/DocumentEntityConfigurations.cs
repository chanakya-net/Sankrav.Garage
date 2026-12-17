using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal sealed class WorkshopDocumentSettingsConfiguration : IEntityTypeConfiguration<WorkshopDocumentSettings>
{
    public void Configure(EntityTypeBuilder<WorkshopDocumentSettings> builder)
    {
        builder.ToTable("workshop_document_settings");
        builder.HasKey(s => s.WorkshopId);
        builder.Property(s => s.LinkDefaultDays).IsRequired();
        builder.Property(s => s.DeleteAfterDeliveryDefault).IsRequired();
        builder.Property(s => s.DeleteAfterDeliveryDays).IsRequired();
        builder.Property(s => s.ApprovalLinkDays).IsRequired();
        builder.Property(s => s.HidePricesFromMechanics).IsRequired();
        builder.Property(s => s.UpdatedAt).IsRequired();

        builder.HasOne<Workshop>()
            .WithOne()
            .HasForeignKey<WorkshopDocumentSettings>(s => s.WorkshopId)
            .HasConstraintName("fk_workshop_document_settings_workshop")
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DocumentVersionConfiguration : IEntityTypeConfiguration<DocumentVersion>
{
    public void Configure(EntityTypeBuilder<DocumentVersion> builder)
    {
        builder.ToTable("document_versions");
        builder.HasKey(d => d.Id);
        builder.HasAlternateKey(d => new { d.WorkshopId, d.Id }).HasName("ak_document_versions_workshop_id_id");

        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(d => d.Version).IsRequired();
        builder.Property(d => d.SchemaVersion).IsRequired();
        builder.Property(d => d.ContentJson).HasColumnName("content").HasColumnType("jsonb").IsRequired();
        builder.Property(d => d.ContentHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(d => d.Language).HasMaxLength(16).IsRequired();
        builder.Property(d => d.CreatedAt).IsRequired();

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(d => new { d.WorkshopId, d.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_document_versions_jobs")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(d => new { d.WorkshopId, d.CreatedBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_document_versions_created_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(d => new { d.WorkshopId, d.JobId, d.Kind, d.Version })
            .IsUnique()
            .HasDatabaseName("ux_document_versions_workshop_job_kind_version");
        builder.HasIndex(d => new { d.WorkshopId, d.JobId, d.CreatedAt })
            .HasDatabaseName("ix_document_versions_workshop_job_created");
        builder.HasIndex(d => new { d.WorkshopId, d.CreatedBy })
            .HasDatabaseName("ix_document_versions_workshop_created_by");
    }
}

internal sealed class DocumentPhotoConfiguration : IEntityTypeConfiguration<DocumentPhoto>
{
    public void Configure(EntityTypeBuilder<DocumentPhoto> builder)
    {
        builder.ToTable("document_photos");
        builder.HasKey(p => new { p.WorkshopId, p.DocumentId, p.SourcePhotoId });

        builder.Property(p => p.SortOrder).IsRequired();
        builder.Property(p => p.BlobPath).HasMaxLength(DocumentPhoto.BlobPathMaxLength).IsRequired();
        builder.Property(p => p.ContentHash).HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(p => p.Bytes).IsRequired();

        builder.HasOne<DocumentVersion>()
            .WithMany()
            .HasForeignKey(p => new { p.WorkshopId, p.DocumentId })
            .HasPrincipalKey(d => new { d.WorkshopId, d.Id })
            .HasConstraintName("fk_document_photos_document_versions")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.WorkshopId, p.DocumentId, p.SortOrder })
            .HasDatabaseName("ix_document_photos_workshop_document_order");
    }
}

internal sealed class DocumentLinkConfiguration : IEntityTypeConfiguration<DocumentLink>
{
    public void Configure(EntityTypeBuilder<DocumentLink> builder)
    {
        builder.ToTable("document_links");
        builder.HasKey(l => l.Id);
        builder.HasAlternateKey(l => new { l.WorkshopId, l.Id }).HasName("ak_document_links_workshop_id_id");

        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.TokenHash)
            .HasConversion(GarageValueConverters.NullableHexToBytea)
            .HasColumnType("bytea");
        builder.Property(l => l.RecipientEmail).HasMaxLength(Customer.EmailMaxLength);
        builder.Property(l => l.RecipientEmailMasked).HasMaxLength(Customer.EmailMaxLength).IsRequired();
        builder.Property(l => l.AccessCodeHash)
            .HasConversion(GarageValueConverters.NullableHexToBytea)
            .HasColumnType("bytea");
        builder.Property(l => l.CodeQueuedAt).IsRequired();
        builder.Property(l => l.CodeEmailStatus).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(l => l.FailedAttempts).IsRequired();
        builder.Property(l => l.DailyFailedAttempts).IsRequired();
        builder.Property(l => l.LockedUntilResend).IsRequired();
        builder.Property(l => l.ExpiresAt).IsRequired();
        builder.Property(l => l.EndsAt).IsRequired();
        builder.Property(l => l.EndReason).HasConversion<string>().HasMaxLength(24);
        builder.Property(l => l.CreatedAt).IsRequired();

        builder.HasOne<DocumentVersion>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.DocumentId })
            .HasPrincipalKey(d => new { d.WorkshopId, d.Id })
            .HasConstraintName("fk_document_links_document_versions")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_document_links_jobs")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.CreatedBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_document_links_created_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(l => new { l.WorkshopId, l.DocumentId, l.CreatedAt })
            .HasDatabaseName("ix_document_links_workshop_document_created");
        builder.HasIndex(l => new { l.WorkshopId, l.JobId })
            .HasDatabaseName("ix_document_links_workshop_job");
        builder.HasIndex(l => l.TokenHash)
            .IsUnique()
            .HasFilter("token_hash IS NOT NULL")
            .HasDatabaseName("ux_document_links_token_hash");
        builder.HasIndex(l => l.EndsAt)
            .HasFilter("ended_at IS NULL")
            .HasDatabaseName("ix_document_links_ends_at_active");
        builder.HasIndex(l => l.CodeQueuedAt)
            .HasFilter("ended_at IS NULL AND code_email_status = 'Queued'")
            .HasDatabaseName("ix_document_links_queued_active");
        builder.HasIndex(l => new { l.WorkshopId, l.CreatedBy })
            .HasDatabaseName("ix_document_links_workshop_created_by");
    }
}

internal sealed class DocumentViewSessionConfiguration : IEntityTypeConfiguration<DocumentViewSession>
{
    public void Configure(EntityTypeBuilder<DocumentViewSession> builder)
    {
        builder.ToTable("document_view_sessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.SessionHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(s => s.ExpiresAt).IsRequired();
        builder.Property(s => s.CreatedAt).IsRequired();

        builder.HasOne<DocumentLink>()
            .WithMany()
            .HasForeignKey(s => new { s.WorkshopId, s.LinkId })
            .HasPrincipalKey(l => new { l.WorkshopId, l.Id })
            .HasConstraintName("fk_document_view_sessions_links")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(s => new { s.WorkshopId, s.LinkId })
            .HasDatabaseName("ix_document_view_sessions_workshop_link");
        builder.HasIndex(s => s.SessionHash)
            .IsUnique()
            .HasDatabaseName("ux_document_view_sessions_session_hash");
        builder.HasIndex(s => s.ExpiresAt)
            .HasDatabaseName("ix_document_view_sessions_expires_at");
    }
}
