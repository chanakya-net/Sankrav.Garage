using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal sealed class JobPhotoConfiguration : IEntityTypeConfiguration<JobPhoto>
{
    public void Configure(EntityTypeBuilder<JobPhoto> builder)
    {
        builder.ToTable("job_photos");

        // Photo IDs are made on the phone, so they are only unique within a workshop, like note IDs.
        builder.HasKey(p => new { p.WorkshopId, p.Id });
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Kind).HasConversion<short>().IsRequired();
        builder.Property(p => p.ContentHash).HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(p => p.TakenAt).IsRequired();
        builder.Property(p => p.TakenAtSource).HasConversion<short>().IsRequired();
        builder.Property(p => p.Latitude).HasPrecision(9, 6);
        builder.Property(p => p.Longitude).HasPrecision(9, 6);
        builder.Property(p => p.LocationAccuracyM).HasColumnName("location_accuracy_m").HasPrecision(8, 1);
        builder.Property(p => p.LocationSource).HasConversion<short>().IsRequired();
        builder.Property(p => p.UploadedAt).IsRequired();
        builder.Ignore(p => p.Evidence);
        builder.Ignore(p => p.PhoneClockLooksWrong);

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(p => new { p.WorkshopId, p.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_job_photos_jobs")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(p => new { p.WorkshopId, p.MemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_job_photos_member")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(p => new { p.WorkshopId, p.RemovedByMemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_job_photos_removed_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.WorkshopId, p.JobId, p.UploadedAt }).HasDatabaseName("ix_job_photos_workshop_job_uploaded");
        builder.HasIndex(p => new { p.WorkshopId, p.MemberId }).HasDatabaseName("ix_job_photos_workshop_member");
        builder.HasIndex(p => new { p.WorkshopId, p.RemovedByMemberId }).HasDatabaseName("ix_job_photos_workshop_removed_by");
    }
}

internal sealed class WorkshopStorageDayConfiguration : IEntityTypeConfiguration<WorkshopStorageDay>
{
    public void Configure(EntityTypeBuilder<WorkshopStorageDay> builder)
    {
        builder.ToTable("workshop_storage_days");
        builder.HasKey(d => new { d.WorkshopId, d.Day });
        builder.HasOne<Workshop>()
            .WithMany()
            .HasForeignKey(d => d.WorkshopId)
            .HasConstraintName("fk_workshop_storage_days_workshop")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
