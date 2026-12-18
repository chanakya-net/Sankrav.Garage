using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal static class WorkColumnTypes
{
    /// <summary>Quantities: up to 99,999.999, exactly three decimal places, never binary floating point.</summary>
    public const string Quantity = "numeric(8,3)";
    public const int WordingHashLength = 32;
}

internal sealed class JobLineConfiguration : IEntityTypeConfiguration<JobLine>
{
    public void Configure(EntityTypeBuilder<JobLine> builder)
    {
        builder.ToTable("job_lines");
        builder.HasKey(l => l.Id);
        builder.HasAlternateKey(l => new { l.WorkshopId, l.Id }).HasName("ak_job_lines_workshop_id_id");
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(l => l.Description).HasMaxLength(JobLine.DescriptionMaxLength).IsRequired();
        builder.Property(l => l.ReasonNeeded).HasMaxLength(JobLine.ReasonMaxLength);
        builder.Property(l => l.ImpactIfNotDone).HasMaxLength(JobLine.ReasonMaxLength);
        builder.Property(l => l.Unit).HasMaxLength(JobLine.UnitMaxLength).IsRequired();
        builder.Property(l => l.PlannedQuantity).HasColumnType(WorkColumnTypes.Quantity).IsRequired();
        builder.Property(l => l.Attention).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(l => l.SortOrder).IsRequired();
        builder.Property(l => l.CreatedAt).IsRequired();
        builder.Property(l => l.UpdatedAt).IsRequired();
        builder.Ignore(l => l.WordingHash);

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_job_lines_jobs")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.ProposedBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_job_lines_proposed_by")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Favourite>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.FavouriteId })
            .HasPrincipalKey(f => new { f.WorkshopId, f.Id })
            .HasConstraintName("fk_job_lines_favourites")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(l => new { l.WorkshopId, l.JobId, l.SortOrder }).HasDatabaseName("ix_job_lines_workshop_job_order");
        builder.HasIndex(l => new { l.WorkshopId, l.ProposedBy }).HasDatabaseName("ix_job_lines_workshop_proposed_by");
        builder.HasIndex(l => new { l.WorkshopId, l.FavouriteId }).HasDatabaseName("ix_job_lines_workshop_favourite");
        builder.ToTable(t => t.HasCheckConstraint("ck_job_lines_quantity", "planned_quantity > 0"));
        builder.ToTable(t => t.HasCheckConstraint("ck_job_lines_price", "unit_price_paise IS NULL OR unit_price_paise >= 0"));
    }
}

internal sealed class FavouriteConfiguration : IEntityTypeConfiguration<Favourite>
{
    public void Configure(EntityTypeBuilder<Favourite> builder)
    {
        builder.ToTable("favourites");
        builder.HasKey(f => f.Id);
        builder.HasAlternateKey(f => new { f.WorkshopId, f.Id }).HasName("ak_favourites_workshop_id_id");
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(f => f.Description).HasMaxLength(JobLine.DescriptionMaxLength).IsRequired();
        builder.Property(f => f.ReasonNeeded).HasMaxLength(JobLine.ReasonMaxLength);
        builder.Property(f => f.ImpactIfNotDone).HasMaxLength(JobLine.ReasonMaxLength);
        builder.Property(f => f.Unit).HasMaxLength(JobLine.UnitMaxLength).IsRequired();
        builder.Property(f => f.UnitPricePaise).IsRequired();
        builder.Property(f => f.CreatedAt).IsRequired();
        builder.Property(f => f.UpdatedAt).IsRequired();

        builder.HasOne<Workshop>()
            .WithMany()
            .HasForeignKey(f => f.WorkshopId)
            .HasConstraintName("fk_favourites_workshop")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(f => new { f.WorkshopId, f.CreatedBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_favourites_created_by")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(f => new { f.WorkshopId, f.Description })
            .HasFilter("removed_at IS NULL")
            .HasDatabaseName("ix_favourites_workshop_description_live");
        builder.HasIndex(f => new { f.WorkshopId, f.CreatedBy }).HasDatabaseName("ix_favourites_workshop_created_by");
    }
}

internal sealed class EstimateLineConfiguration : IEntityTypeConfiguration<EstimateLine>
{
    public void Configure(EntityTypeBuilder<EstimateLine> builder)
    {
        builder.ToTable("estimate_lines");
        builder.HasKey(l => new { l.WorkshopId, l.DocumentId, l.JobLineId });
        builder.Property(l => l.SortOrder).IsRequired();
        builder.Property(l => l.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(l => l.Description).HasMaxLength(JobLine.DescriptionMaxLength).IsRequired();
        builder.Property(l => l.Unit).HasMaxLength(JobLine.UnitMaxLength).IsRequired();
        builder.Property(l => l.Quantity).HasColumnType(WorkColumnTypes.Quantity).IsRequired();
        builder.Property(l => l.UnitPricePaise).IsRequired();
        builder.Property(l => l.TotalPaise).IsRequired();
        builder.Property(l => l.ReasonNeeded).HasMaxLength(JobLine.ReasonMaxLength);
        builder.Property(l => l.ImpactIfNotDone).HasMaxLength(JobLine.ReasonMaxLength);
        builder.Property(l => l.NeedsApproval).IsRequired();
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(l => l.Change).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(l => l.WordingHash).HasMaxLength(WorkColumnTypes.WordingHashLength).IsRequired();

        builder.HasOne<DocumentVersion>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.DocumentId })
            .HasPrincipalKey(d => new { d.WorkshopId, d.Id })
            .HasConstraintName("fk_estimate_lines_document_versions")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<JobLine>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.JobLineId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_estimate_lines_job_lines")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(l => new { l.WorkshopId, l.JobLineId }).HasDatabaseName("ix_estimate_lines_workshop_job_line");
    }
}

internal sealed class ApprovalRequestConfiguration : IEntityTypeConfiguration<ApprovalRequest>
{
    public void Configure(EntityTypeBuilder<ApprovalRequest> builder)
    {
        builder.ToTable("approval_requests");
        builder.HasKey(r => r.Id);
        builder.HasAlternateKey(r => new { r.WorkshopId, r.Id }).HasName("ak_approval_requests_workshop_id_id");
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.TokenHash).HasConversion(GarageValueConverters.NullableHexToBytea).HasColumnType("bytea");
        builder.Property(r => r.RecipientEmail).HasMaxLength(Customer.EmailMaxLength).IsRequired();
        builder.Property(r => r.RecipientEmailMasked).HasMaxLength(Customer.EmailMaxLength).IsRequired();
        builder.Property(r => r.IdentityCheckHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.EmailStatus).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.EmailQueuedAt).IsRequired();
        builder.Property(r => r.ExpiresAt).IsRequired();
        builder.Property(r => r.FailedIdentityChecks).IsRequired();
        builder.Property(r => r.SentAt).IsRequired();
        builder.Property(r => r.Language).HasMaxLength(16).IsRequired();
        builder.Property(r => r.EstimatedTotalPaise).IsRequired();
        builder.Property(r => r.SenderChangedContact).IsRequired();

        builder.HasOne<DocumentVersion>()
            .WithMany()
            .HasForeignKey(r => new { r.WorkshopId, r.DocumentId })
            .HasPrincipalKey(d => new { d.WorkshopId, d.Id })
            .HasConstraintName("fk_approval_requests_document_versions")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(r => new { r.WorkshopId, r.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_approval_requests_jobs")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(r => new { r.WorkshopId, r.SentBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_approval_requests_sent_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => r.TokenHash)
            .IsUnique()
            .HasFilter("token_hash IS NOT NULL")
            .HasDatabaseName("ux_approval_requests_token_hash");
        builder.HasIndex(r => new { r.WorkshopId, r.JobId })
            .IsUnique()
            .HasFilter("status IN ('Sent', 'Opened')")
            .HasDatabaseName("ux_approval_requests_one_open_per_job");
        builder.HasIndex(r => new { r.WorkshopId, r.JobId, r.SentAt }).HasDatabaseName("ix_approval_requests_workshop_job_sent");
        builder.HasIndex(r => new { r.WorkshopId, r.DocumentId }).HasDatabaseName("ix_approval_requests_workshop_document");
        builder.HasIndex(r => new { r.WorkshopId, r.SentBy }).HasDatabaseName("ix_approval_requests_workshop_sent_by");
        builder.HasIndex(r => r.ExpiresAt)
            .HasFilter("status IN ('Sent', 'Opened')")
            .HasDatabaseName("ix_approval_requests_expires_at_open");
    }
}

internal sealed class ApprovalViewSessionConfiguration : IEntityTypeConfiguration<ApprovalViewSession>
{
    public void Configure(EntityTypeBuilder<ApprovalViewSession> builder)
    {
        builder.ToTable("approval_view_sessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.SessionHash).HasConversion(GarageValueConverters.HexToBytea).HasColumnType("bytea").IsRequired();
        builder.Property(s => s.ExpiresAt).IsRequired();
        builder.Property(s => s.CreatedAt).IsRequired();

        builder.HasOne<ApprovalRequest>()
            .WithMany()
            .HasForeignKey(s => new { s.WorkshopId, s.RequestId })
            .HasPrincipalKey(r => new { r.WorkshopId, r.Id })
            .HasConstraintName("fk_approval_view_sessions_requests")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.WorkshopId, s.RequestId }).HasDatabaseName("ix_approval_view_sessions_workshop_request");
        builder.HasIndex(s => s.SessionHash).IsUnique().HasDatabaseName("ux_approval_view_sessions_session_hash");
        builder.HasIndex(s => s.ExpiresAt).HasDatabaseName("ix_approval_view_sessions_expires_at");
    }
}

internal sealed class ApprovalConfiguration : IEntityTypeConfiguration<Approval>
{
    public void Configure(EntityTypeBuilder<Approval> builder)
    {
        builder.ToTable("approvals");
        builder.HasKey(a => a.Id);
        builder.HasAlternateKey(a => new { a.WorkshopId, a.Id }).HasName("ak_approvals_workshop_id_id");
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Decision).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(a => a.ApprovedByName).HasMaxLength(Approval.NameMaxLength).IsRequired();
        builder.Property(a => a.Method).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(a => a.CustomerComment).HasMaxLength(Approval.CommentMaxLength);
        builder.Property(a => a.EvidenceNote).HasMaxLength(Approval.NoteMaxLength);
        builder.Property(a => a.RecipientEmail).HasMaxLength(Customer.EmailMaxLength);
        builder.Property(a => a.ClientAddress).HasMaxLength(64);
        builder.Property(a => a.ClientAgent).HasMaxLength(Approval.ClientAgentMaxLength);
        builder.Property(a => a.Concern).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(a => a.At).IsRequired();

        builder.HasOne<DocumentVersion>()
            .WithMany()
            .HasForeignKey(a => new { a.WorkshopId, a.DocumentId })
            .HasPrincipalKey(d => new { d.WorkshopId, d.Id })
            .HasConstraintName("fk_approvals_document_versions")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(a => new { a.WorkshopId, a.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_approvals_jobs")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApprovalRequest>()
            .WithMany()
            .HasForeignKey(a => new { a.WorkshopId, a.RequestId })
            .HasPrincipalKey(r => new { r.WorkshopId, r.Id })
            .HasConstraintName("fk_approvals_requests")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(a => new { a.WorkshopId, a.RecordedBy })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_approvals_recorded_by")
            .OnDelete(DeleteBehavior.Restrict);

        // One answer per estimate version: whichever answer commits first wins, the other gets a unique violation.
        builder.HasIndex(a => new { a.WorkshopId, a.DocumentId }).IsUnique().HasDatabaseName("ux_approvals_workshop_document");
        builder.HasIndex(a => new { a.WorkshopId, a.RequestId })
            .IsUnique()
            .HasFilter("request_id IS NOT NULL")
            .HasDatabaseName("ux_approvals_workshop_request");
        builder.HasIndex(a => new { a.WorkshopId, a.JobId, a.At }).HasDatabaseName("ix_approvals_workshop_job_at");
        builder.HasIndex(a => new { a.WorkshopId, a.RecordedBy }).HasDatabaseName("ix_approvals_workshop_recorded_by");
    }
}

internal sealed class ApprovalLineConfiguration : IEntityTypeConfiguration<ApprovalLine>
{
    public void Configure(EntityTypeBuilder<ApprovalLine> builder)
    {
        builder.ToTable("approval_lines");
        builder.HasKey(l => new { l.WorkshopId, l.ApprovalId, l.JobLineId });
        builder.Property(l => l.Decision).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(l => l.Quantity).HasColumnType(WorkColumnTypes.Quantity).IsRequired();
        builder.Property(l => l.UnitPricePaise).IsRequired();
        builder.Property(l => l.WordingHash).HasMaxLength(WorkColumnTypes.WordingHashLength).IsRequired();
        builder.Property(l => l.CustomerNote).HasMaxLength(Approval.NoteMaxLength);

        builder.HasOne<Approval>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.ApprovalId })
            .HasPrincipalKey(a => new { a.WorkshopId, a.Id })
            .HasConstraintName("fk_approval_lines_approvals")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<JobLine>()
            .WithMany()
            .HasForeignKey(l => new { l.WorkshopId, l.JobLineId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_approval_lines_job_lines")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(l => new { l.WorkshopId, l.JobLineId }).HasDatabaseName("ix_approval_lines_workshop_job_line");
    }
}

internal sealed class WorkEntryConfiguration : IEntityTypeConfiguration<WorkEntry>
{
    public void Configure(EntityTypeBuilder<WorkEntry> builder)
    {
        builder.ToTable("work_entries");

        // The ID is made on the phone, so it is unique only within the workshop, like notes and photos.
        builder.HasKey(e => new { e.WorkshopId, e.Id });
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Quantity).HasColumnType(WorkColumnTypes.Quantity).IsRequired();
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(e => e.Reason).HasMaxLength(WorkEntry.ReasonMaxLength);
        builder.Property(e => e.OnDeclinedLine).IsRequired();
        builder.Property(e => e.CreatedAt).IsRequired();

        builder.HasOne<JobLine>()
            .WithMany()
            .HasForeignKey(e => new { e.WorkshopId, e.JobLineId })
            .HasPrincipalKey(l => new { l.WorkshopId, l.Id })
            .HasConstraintName("fk_work_entries_job_lines")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(e => new { e.WorkshopId, e.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_work_entries_jobs")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(e => new { e.WorkshopId, e.MemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_work_entries_member")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.WorkshopId, e.JobId, e.CreatedAt }).HasDatabaseName("ix_work_entries_workshop_job_created");
        builder.HasIndex(e => new { e.WorkshopId, e.JobLineId }).HasDatabaseName("ix_work_entries_workshop_job_line");
        builder.HasIndex(e => new { e.WorkshopId, e.MemberId }).HasDatabaseName("ix_work_entries_workshop_member");
    }
}

internal sealed class StaffAlertConfiguration : IEntityTypeConfiguration<StaffAlert>
{
    public void Configure(EntityTypeBuilder<StaffAlert> builder)
    {
        builder.ToTable("staff_alerts");
        builder.HasKey(a => a.Id);
        builder.HasAlternateKey(a => new { a.WorkshopId, a.Id }).HasName("ak_staff_alerts_workshop_id_id");
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(a => a.CustomerComment).HasMaxLength(Approval.CommentMaxLength);
        builder.Property(a => a.CreatedAt).IsRequired();

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(a => new { a.WorkshopId, a.JobId })
            .HasPrincipalKey(j => new { j.WorkshopId, j.Id })
            .HasConstraintName("fk_staff_alerts_jobs")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(a => new { a.WorkshopId, a.MemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_staff_alerts_member")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => new { a.WorkshopId, a.MemberId, a.CreatedAt }).HasDatabaseName("ix_staff_alerts_workshop_member_created");
        builder.HasIndex(a => new { a.WorkshopId, a.JobId }).HasDatabaseName("ix_staff_alerts_workshop_job");

        // Existing alerts (before push) get false from the migration's column default, so they are never pushed.
        builder.Property(a => a.PushPending).IsRequired();
        builder.HasIndex(a => new { a.WorkshopId, a.CreatedAt })
            .HasFilter("push_pending")
            .HasDatabaseName("ix_staff_alerts_push_pending");
    }
}

internal sealed class CustomerChangeConfiguration : IEntityTypeConfiguration<CustomerChange>
{
    public void Configure(EntityTypeBuilder<CustomerChange> builder)
    {
        builder.ToTable("customer_changes");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Field).HasMaxLength(24).IsRequired();
        builder.Property(c => c.FromMasked).HasMaxLength(Customer.EmailMaxLength);
        builder.Property(c => c.ToMasked).HasMaxLength(Customer.EmailMaxLength);
        builder.Property(c => c.At).IsRequired();

        builder.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(c => new { c.WorkshopId, c.CustomerId })
            .HasPrincipalKey(c => new { c.WorkshopId, c.Id })
            .HasConstraintName("fk_customer_changes_customers")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(c => new { c.WorkshopId, c.MemberId })
            .HasPrincipalKey(m => new { m.WorkshopId, m.Id })
            .HasConstraintName("fk_customer_changes_member")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.WorkshopId, c.CustomerId, c.At }).HasDatabaseName("ix_customer_changes_workshop_customer_at");
        builder.HasIndex(c => new { c.WorkshopId, c.MemberId }).HasDatabaseName("ix_customer_changes_workshop_member");
    }
}
