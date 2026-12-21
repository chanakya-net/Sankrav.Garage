using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed class AccountLink
{
    public Guid Id { get; set; }
    public Guid StaffUserId { get; set; }
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
    public DateTimeOffset LinkedAt { get; set; }
    public DateTimeOffset? LinkAcknowledgedAt { get; set; }
    public DateTimeOffset? ProtectionAcknowledgedAt { get; set; }
    public bool Retired { get; set; }
    public long ProfileVersion { get; set; }
    public long ContactVersion { get; set; }
    public long ProjectedAt { get; set; }
}

internal sealed class EventStream
{
    public required string Issuer { get; set; }
    public long Position { get; set; }
    public bool Uncertain { get; set; }
    public bool Quarantined { get; set; }
}

internal static class IdentityModel
{
    public static void Configure(ModelBuilder model)
    {
        var links = model.Entity<AccountLink>().ToTable("identity_links");
        links.HasKey(l => l.Id);
        links.HasOne<StaffUser>().WithMany().HasForeignKey(l => l.StaffUserId);
        links.HasIndex(l => new { l.Issuer, l.Subject }).IsUnique();
        links.HasIndex(l => l.StaffUserId).IsUnique().HasFilter("NOT retired");
        var sessions = model.Entity<StaffSession>();
        sessions.HasOne<AccountLink>().WithMany().HasForeignKey(s => s.IdentityLinkId);
        sessions.HasIndex(s => s.ProviderSid).HasFilter("revoked_at IS NULL AND consumed_at IS NULL");
        model.Entity<EventStream>().ToTable("identity_streams").HasKey(s => s.Issuer);
    }
}
