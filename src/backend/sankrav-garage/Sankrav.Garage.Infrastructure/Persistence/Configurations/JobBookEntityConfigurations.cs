using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Domain.Work;
using Sankrav.Garage.Infrastructure.Persistence.JobBook;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

// Child rows reference their parent through (workshop_id, id) so a row can never point at another workshop's data,
// even though foreign-key checks run outside row-level security.
internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("customers");
        builder.HasKey(c => c.Id);
        builder.HasAlternateKey(c => new { c.WorkshopId, c.Id }).HasName("ak_customers_workshop_id_id");

        builder.Property(c => c.Name).HasMaxLength(Customer.NameMaxLength).IsRequired();
        builder.Property(c => c.Phone).HasMaxLength(Customer.PhoneMaxLength).IsRequired();
        builder.Property(c => c.PhoneNormalized).HasMaxLength(Customer.PhoneMaxLength).IsRequired();
        builder.Property(c => c.Email).HasMaxLength(Customer.EmailMaxLength);
        builder.Property(c => c.CreatedAt).IsRequired();
        builder.Property(c => c.UpdatedAt).IsRequired();

        builder.Property(c => c.MessagesNotice).HasMaxLength(Customer.NoticeMaxLength);

        builder.HasOne<Workshop>().WithMany().HasForeignKey(c => c.WorkshopId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(c => new { c.WorkshopId, c.MessagesAnsweredBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_customers_messages_answered_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(c => new { c.WorkshopId, c.MessagesAnsweredBy }).HasDatabaseName("ix_customers_messages_answered_by");
        builder.HasIndex(c => new { c.WorkshopId, c.PhoneNormalized }).HasDatabaseName("ix_customers_workshop_phone");
        builder.HasIndex(c => new { c.WorkshopId, c.Name }).HasDatabaseName("ix_customers_workshop_name");
    }
}

internal sealed class VehicleConfiguration : IEntityTypeConfiguration<Vehicle>
{
    public void Configure(EntityTypeBuilder<Vehicle> builder)
    {
        builder.ToTable("vehicles", table => table.HasCheckConstraint(
            "ck_vehicles_fuel_type", "fuel_type IN ('petrol', 'diesel', 'electric', 'hybrid')"));
        builder.Property(v => v.FuelType).HasMaxLength(16);
        builder.HasKey(v => v.Id);
        builder.HasAlternateKey(v => new { v.WorkshopId, v.Id }).HasName("ak_vehicles_workshop_id_id");

        builder.Property(v => v.RegistrationNumber).HasMaxLength(Vehicle.RegistrationMaxLength).IsRequired();
        builder.Property(v => v.RegistrationNormalized).HasMaxLength(Vehicle.RegistrationMaxLength).IsRequired();
        builder.Property(v => v.MakeModel).HasMaxLength(Vehicle.MakeModelMaxLength);
        builder.Property(v => v.CreatedAt).IsRequired();
        builder.Property(v => v.UpdatedAt).IsRequired();

        builder.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(v => new { v.WorkshopId, v.CustomerId })
            .HasPrincipalKey(c => new { c.WorkshopId, c.Id })
            .HasConstraintName("fk_vehicles_customers")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(v => new { v.WorkshopId, v.RegistrationNormalized }).HasDatabaseName("ix_vehicles_workshop_registration");
        builder.HasIndex(v => new { v.WorkshopId, v.CustomerId }).HasDatabaseName("ix_vehicles_workshop_customer");
    }
}

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> builder)
    {
        builder.ToTable("jobs");
        builder.HasKey(j => j.Id);
        builder.HasAlternateKey(j => new { j.WorkshopId, j.Id }).HasName("ak_jobs_workshop_id_id");

        builder.Property(j => j.JobNumber).HasMaxLength(Job.JobNumberMaxLength).IsRequired();
        builder.Property(j => j.Mode).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(j => j.WorkStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(j => j.DelayReason).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(j => j.Revision).IsRequired();
        builder.Property(j => j.OpenedAt).IsRequired();
        builder.Property(j => j.UpdatedAt).IsRequired();
        builder.Property(j => j.CustomerNameAtIntake).HasMaxLength(Customer.NameMaxLength).IsRequired();
        builder.Property(j => j.CustomerPhoneAtIntake).HasMaxLength(Customer.PhoneMaxLength).IsRequired();
        builder.Property(j => j.CustomerPhoneNormalizedAtIntake).HasMaxLength(Customer.PhoneMaxLength).IsRequired();
        builder.Property(j => j.RegistrationAtIntake).HasMaxLength(Vehicle.RegistrationMaxLength).IsRequired();
        builder.Property(j => j.RegistrationNormalizedAtIntake).HasMaxLength(Vehicle.RegistrationMaxLength).IsRequired();
        builder.Property(j => j.MakeModelAtIntake).HasMaxLength(Vehicle.MakeModelMaxLength);
        builder.Property(j => j.ApprovalState).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(j => j.ExternalBillNumber).HasMaxLength(CompletionBuilder.BillNumberMaxLength);
        builder.Property(j => j.DifferenceReason).HasMaxLength(CompletionBuilder.DifferenceReasonMaxLength);
        builder.Ignore(j => j.IsClosed);
        builder.Ignore(j => j.IsWorkLocked);
        builder.Ignore(j => j.IsWorkComplete);

        builder.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(j => new { j.WorkshopId, j.CustomerId })
            .HasPrincipalKey(c => new { c.WorkshopId, c.Id })
            .HasConstraintName("fk_jobs_customers")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Vehicle>()
            .WithMany()
            .HasForeignKey(j => new { j.WorkshopId, j.VehicleId })
            .HasPrincipalKey(v => new { v.WorkshopId, v.Id })
            .HasConstraintName("fk_jobs_vehicles")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(j => new { j.WorkshopId, j.AssignedMemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_jobs_assigned_member")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(j => new { j.WorkshopId, j.JobNumber }).IsUnique().HasDatabaseName("ux_jobs_workshop_job_number");
        builder.HasIndex(j => new { j.WorkshopId, j.WorkStatus, j.OpenedAt }).HasDatabaseName("ix_jobs_workshop_status_opened");
        builder.HasIndex(j => new { j.WorkshopId, j.AssignedMemberId }).HasDatabaseName("ix_jobs_workshop_assigned_member");
        builder.HasIndex(j => new { j.WorkshopId, j.CustomerId }).HasDatabaseName("ix_jobs_workshop_customer");
        builder.HasIndex(j => new { j.WorkshopId, j.VehicleId, j.OpenedAt }).HasDatabaseName("ix_jobs_workshop_vehicle_opened");
    }
}

internal sealed class JobIntakeConfiguration : IEntityTypeConfiguration<JobIntake>
{
    public void Configure(EntityTypeBuilder<JobIntake> builder)
    {
        builder.ToTable("job_intakes");
        builder.HasKey(i => i.JobId);
        builder.Ignore(i => i.Details);

        builder.Property(i => i.Complaint).HasMaxLength(JobIntakeDetails.TextMaxLength);
        builder.Property(i => i.RequestedWork).HasMaxLength(JobIntakeDetails.TextMaxLength);
        builder.Property(i => i.Belongings).HasMaxLength(JobIntakeDetails.TextMaxLength);
        builder.Property(i => i.ExistingDamage).HasMaxLength(JobIntakeDetails.TextMaxLength);

        builder.HasOne<Job>()
            .WithOne()
            .HasForeignKey<JobIntake>(i => new { i.WorkshopId, i.JobId })
            .HasPrincipalKey<Job>(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_job_intakes_jobs")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(i => new { i.WorkshopId, i.JobId }).IsUnique().HasDatabaseName("ux_job_intakes_workshop_job");
    }
}

internal sealed class JobNoteConfiguration : IEntityTypeConfiguration<JobNote>
{
    public void Configure(EntityTypeBuilder<JobNote> builder)
    {
        builder.ToTable("job_notes");

        // Note IDs are made on the phone, so they are only unique within a workshop. A global key would let
        // one workshop learn that another already used an ID.
        builder.HasKey(n => new { n.WorkshopId, n.Id });
        builder.Property(n => n.Id).ValueGeneratedNever();
        builder.Property(n => n.Body).HasMaxLength(JobNote.BodyMaxLength).IsRequired();
        builder.Property(n => n.CreatedAt).IsRequired();

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(n => new { n.WorkshopId, n.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_job_notes_jobs")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(n => new { n.WorkshopId, n.MemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_job_notes_member")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(n => new { n.WorkshopId, n.JobId, n.CreatedAt }).HasDatabaseName("ix_job_notes_workshop_job_created");
        builder.HasIndex(n => new { n.WorkshopId, n.MemberId }).HasDatabaseName("ix_job_notes_workshop_member");
    }
}

internal sealed class JobEventConfiguration : IEntityTypeConfiguration<JobEvent>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly ValueConverter<IReadOnlyList<JobFieldChange>, string> ChangesConverter = new(
        changes => JsonSerializer.Serialize(changes, JsonOptions),
        json => JsonSerializer.Deserialize<List<JobFieldChange>>(json, JsonOptions) ?? new List<JobFieldChange>());

    private static readonly ValueComparer<IReadOnlyList<JobFieldChange>> ChangesComparer = new(
        (a, b) => a != null && b != null && a.SequenceEqual(b),
        changes => changes.Aggregate(0, (hash, change) => HashCode.Combine(hash, change.GetHashCode())),
        changes => changes.ToList());

    public void Configure(EntityTypeBuilder<JobEvent> builder)
    {
        builder.ToTable("job_events");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(e => e.Changes)
            .HasConversion(ChangesConverter, ChangesComparer)
            .HasColumnName("change")
            .HasColumnType("jsonb")
            .IsRequired();
        builder.Property(e => e.At).IsRequired();

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(e => new { e.WorkshopId, e.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_job_events_jobs")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(e => new { e.WorkshopId, e.MemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_job_events_member")
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.WorkshopId, e.JobId, e.At }).HasDatabaseName("ix_job_events_workshop_job_at");
        builder.HasIndex(e => new { e.WorkshopId, e.MemberId }).HasDatabaseName("ix_job_events_workshop_member");
    }
}

internal sealed class JobNumberCounterConfiguration : IEntityTypeConfiguration<JobNumberCounterRecord>
{
    public void Configure(EntityTypeBuilder<JobNumberCounterRecord> builder)
    {
        builder.ToTable("job_number_counters");
        builder.HasKey(c => c.WorkshopId);
        builder.Property(c => c.LastValue).IsRequired();
        builder.HasOne<Workshop>().WithMany().HasForeignKey(c => c.WorkshopId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RequestKeyRecordConfiguration : IEntityTypeConfiguration<RequestKeyRecord>
{
    public void Configure(EntityTypeBuilder<RequestKeyRecord> builder)
    {
        builder.ToTable("request_keys");
        builder.HasKey(r => new { r.WorkshopId, r.Scope, r.Key });
        builder.Property(r => r.Scope).HasMaxLength(64).IsRequired();
        builder.Property(r => r.ContentHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(r => r.ResultId).IsRequired();
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.HasOne<Workshop>().WithMany().HasForeignKey(r => r.WorkshopId).OnDelete(DeleteBehavior.Cascade);
    }
}
