using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Infrastructure.RateLimiting;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal sealed class WorkshopConfiguration : IEntityTypeConfiguration<Workshop>
{
    public void Configure(EntityTypeBuilder<Workshop> builder)
    {
        builder.ToTable("workshops");
        builder.HasKey(w => w.Id);

        builder.Property(w => w.Name).HasMaxLength(200).IsRequired();
        builder.Property(w => w.Phone).HasMaxLength(32).IsRequired();
        builder.Property(w => w.Address).HasMaxLength(500).IsRequired();
        builder.Property(w => w.TimeZone).HasMaxLength(64).IsRequired();
        builder.Property(w => w.DocumentLanguage).HasMaxLength(16).IsRequired();
        builder.Property(w => w.JobAgeingDays).IsRequired();
        builder.Property(w => w.CreatedAt).IsRequired();
        builder.Property(w => w.UpdatedAt).IsRequired();
    }
}

internal sealed class StaffUserConfiguration : IEntityTypeConfiguration<StaffUser>
{
    public void Configure(EntityTypeBuilder<StaffUser> builder)
    {
        builder.ToTable("staff_users");
        builder.HasKey(u => u.Id);

        builder.Property(u => u.DisplayName).HasMaxLength(160).IsRequired();
        builder.Property(u => u.Email).HasMaxLength(254);
        builder.Property(u => u.EmailNormalized).HasMaxLength(254);
        builder.Property(u => u.Phone).HasMaxLength(32);
        builder.Property(u => u.PasswordHash).HasMaxLength(200).IsRequired();
        builder.Property(u => u.SecurityVersion).IsRequired();
        builder.Property(u => u.IsActive).IsRequired();
        builder.Property(u => u.FailedCodeAttempts).IsRequired();
        builder.Property(u => u.CodeCooldownUntil);
        builder.Property(u => u.CreatedAt).IsRequired();
        builder.Property(u => u.UpdatedAt).IsRequired();

        builder.HasIndex(u => u.EmailNormalized)
            .IsUnique()
            .HasFilter("email_normalized IS NOT NULL")
            .HasDatabaseName("ix_staff_users_email_normalized");
    }
}

internal sealed class AuthVerificationCodeConfiguration : IEntityTypeConfiguration<AuthVerificationCode>
{
    public void Configure(EntityTypeBuilder<AuthVerificationCode> builder)
    {
        builder.ToTable("auth_verification_codes");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Purpose).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(c => c.CodeHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(c => c.ExpiresAt).IsRequired();
        builder.Property(c => c.AttemptCount).IsRequired();
        builder.Property(c => c.PendingDisplayName).HasMaxLength(160);
        builder.Property(c => c.PendingPhone).HasMaxLength(32);
        builder.Property(c => c.CreatedAt).IsRequired();

        builder.HasOne<StaffUser>()
            .WithMany()
            .HasForeignKey(c => c.StaffUserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => new { c.StaffUserId, c.Purpose, c.CreatedAt })
            .HasDatabaseName("ix_auth_verification_codes_user_purpose_created");
    }
}

internal sealed class WorkshopMemberConfiguration : IEntityTypeConfiguration<WorkshopMember>
{
    public void Configure(EntityTypeBuilder<WorkshopMember> builder)
    {
        builder.ToTable("workshop_members");
        builder.HasKey(m => m.Id);

        builder.Property(m => m.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(m => m.CreatedAt).IsRequired();
        builder.Property(m => m.UpdatedAt).IsRequired();

        builder.HasOne<Workshop>()
            .WithMany()
            .HasForeignKey(m => m.WorkshopId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<StaffUser>()
            .WithMany()
            .HasForeignKey(m => m.StaffUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(m => new { m.WorkshopId, m.Status })
            .HasDatabaseName("ix_workshop_members_workshop_status");

        builder.HasIndex(m => new { m.StaffUserId, m.Status })
            .HasDatabaseName("ix_workshop_members_user_status");

        builder.HasIndex(m => new { m.WorkshopId, m.StaffUserId })
            .IsUnique()
            .HasFilter("status = 'Active'")
            .HasDatabaseName("ux_workshop_members_active_pair");
    }
}

internal sealed class StaffInvitationConfiguration : IEntityTypeConfiguration<StaffInvitation>
{
    public void Configure(EntityTypeBuilder<StaffInvitation> builder)
    {
        builder.ToTable("staff_invitations");
        builder.HasKey(i => i.Id);

        builder.Property(i => i.Email).HasMaxLength(254).IsRequired();
        builder.Property(i => i.EmailNormalized).HasMaxLength(254).IsRequired();
        builder.Property(i => i.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(i => i.TokenHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(i => i.ExpiresAt).IsRequired();
        builder.Property(i => i.CreatedAt).IsRequired();

        builder.HasOne<Workshop>()
            .WithMany()
            .HasForeignKey(i => i.WorkshopId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<WorkshopMember>()
            .WithMany()
            .HasForeignKey(i => i.InvitedByMemberId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(i => new { i.WorkshopId, i.ExpiresAt })
            .HasDatabaseName("ix_staff_invitations_workshop_expires");

        builder.HasIndex(i => i.TokenHash)
            .IsUnique()
            .HasDatabaseName("ux_staff_invitations_token_hash");
    }
}

internal sealed class StaffSessionConfiguration : IEntityTypeConfiguration<StaffSession>
{
    public void Configure(EntityTypeBuilder<StaffSession> builder)
    {
        builder.ToTable("staff_sessions");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.FamilyId).IsRequired();
        builder.Property(s => s.SecurityVersion).IsRequired();
        builder.Property(s => s.RefreshHash)
            .HasConversion(GarageValueConverters.HexToBytea)
            .HasColumnType("bytea")
            .IsRequired();
        builder.Property(s => s.ExpiresAt).IsRequired();
        builder.Property(s => s.RevocationReason).HasMaxLength(64);
        builder.Property(s => s.CreatedAt).IsRequired();

        builder.HasOne<StaffUser>()
            .WithMany()
            .HasForeignKey(s => s.StaffUserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Workshop>()
            .WithMany()
            .HasForeignKey(s => s.WorkshopId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(s => new { s.WorkshopId, s.StaffUserId })
            .HasDatabaseName("ix_staff_sessions_workshop_user");

        builder.HasIndex(s => s.RefreshHash)
            .IsUnique()
            .HasDatabaseName("ux_staff_sessions_refresh_hash");

        builder.HasIndex(s => s.FamilyId)
            .HasDatabaseName("ix_staff_sessions_family_id");

        builder.HasIndex(s => new { s.StaffUserId, s.RevokedAt })
            .HasDatabaseName("ix_staff_sessions_user_revoked");
    }
}

internal sealed class RateLimitBucketRecordConfiguration : IEntityTypeConfiguration<RateLimitBucketRecord>
{
    public void Configure(EntityTypeBuilder<RateLimitBucketRecord> builder)
    {
        builder.ToTable("rate_limit_buckets");
        builder.HasKey(r => new { r.PolicyId, r.BucketKey });

        builder.Property(r => r.PolicyId).HasMaxLength(200).IsRequired();
        builder.Property(r => r.BucketKey).HasMaxLength(128).IsRequired();
        builder.Property(r => r.WindowStart).IsRequired();
        builder.Property(r => r.WindowSeconds).IsRequired();
        builder.Property(r => r.Count).IsRequired();
        builder.Property(r => r.ExpiresAt).IsRequired();

        builder.HasIndex(r => r.ExpiresAt)
            .HasDatabaseName("ix_rate_limit_buckets_expires_at");
    }
}
