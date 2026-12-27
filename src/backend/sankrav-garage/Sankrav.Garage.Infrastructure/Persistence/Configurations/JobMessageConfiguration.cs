using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal sealed class JobMessageConfiguration : IEntityTypeConfiguration<JobMessage>
{
    private static readonly ValueComparer<IReadOnlyList<JobMessageField>> BodyComparer = new(
        (a, b) => a != null && b != null && a.SequenceEqual(b),
        body => body.Aggregate(0, (hash, field) => HashCode.Combine(hash, field.GetHashCode())),
        body => body.ToList());

    public void Configure(EntityTypeBuilder<JobMessage> builder)
    {
        builder.ToTable("job_messages");

        // Message IDs are made by the client, so they are only unique within a workshop.
        builder.HasKey(m => new { m.WorkshopId, m.Id });
        builder.Property(m => m.Id).ValueGeneratedNever();
        // An older version of Garage reads "kind" and knows only this one value.
        builder.Property<string>("KindForOlderVersions")
            .HasColumnName("kind").HasMaxLength(32).HasDefaultValue(nameof(JobMessageKind.JobReceived)).IsRequired();
        builder.Property(m => m.Kind)
            .HasColumnName("subject").HasConversion<string>().HasMaxLength(32).HasDefaultValue(JobMessageKind.JobReceived).IsRequired();
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(m => m.RecipientPhone).HasMaxLength(JobMessage.PhoneMaxLength).IsRequired();
        builder.Property(m => m.TemplateKey).HasMaxLength(JobMessage.TemplateTextMaxLength).IsRequired();
        builder.Property(m => m.Locale).HasMaxLength(JobMessage.TemplateTextMaxLength).IsRequired();
        builder.Property(m => m.Category).HasMaxLength(32).IsRequired();
        builder.Property(m => m.ConsentNotice).HasMaxLength(Customer.NoticeMaxLength);
        builder.Property(m => m.Outcome).HasMaxLength(JobMessage.OutcomeMaxLength);
        builder.Property(m => m.Body)
            .HasConversion(
                body => JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
                json => JsonSerializer.Deserialize<List<JobMessageField>>(json, JsonSerializerOptions.Web)!,
                BodyComparer)
            .HasColumnType("jsonb")
            .IsRequired();

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(m => new { m.WorkshopId, m.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_job_messages_jobs")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(m => new { m.WorkshopId, m.RequestedBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_job_messages_member")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(m => m.DispatchId).IsUnique().HasDatabaseName("ux_job_messages_dispatch");
        builder.HasIndex(m => new { m.WorkshopId, m.RequestedBy }).HasDatabaseName("ix_job_messages_workshop_member");
        builder.HasIndex(m => new { m.WorkshopId, m.NextActionAt })
            .HasFilter("next_action_at IS NOT NULL")
            .HasDatabaseName("ix_job_messages_due");

        // One message of a kind per number, and for a delay one per day it tells. A failed or stopped one may be sent again.
        builder.HasIndex(m => new { m.WorkshopId, m.JobId, m.Kind, m.RecipientPhone })
            .IsUnique()
            .HasFilter("subject <> 'JobDelayed' AND status <> 'Failed'")
            .HasDatabaseName("ux_job_messages_once");
        builder.HasIndex(m => new { m.WorkshopId, m.JobId, m.RecipientPhone, m.HandoverDate })
            .IsUnique()
            .HasFilter("subject = 'JobDelayed' AND status <> 'Failed'")
            .HasDatabaseName("ux_job_messages_delay_once");
    }
}
