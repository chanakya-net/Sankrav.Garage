using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;

namespace Sankrav.Garage.Infrastructure.Persistence.Configurations;

internal sealed class MessageTemplateConfiguration : IEntityTypeConfiguration<MessageTemplateRecord>
{
    public void Configure(EntityTypeBuilder<MessageTemplateRecord> builder)
    {
        builder.ToTable("message_templates");
        builder.HasKey(t => new { t.Key, t.Locale, t.Variant, t.Number });
        builder.Property(t => t.Key).HasMaxLength(128);
        builder.Property(t => t.Locale).HasMaxLength(128);
        builder.Property(t => t.Variant).HasMaxLength(128);
        builder.Property(t => t.Definition)
            .HasConversion(
                t => JsonSerializer.Serialize(t, JsonSerializerOptions.Web),
                json => JsonSerializer.Deserialize<MessageTemplate>(json, JsonSerializerOptions.Web)!)
            .HasColumnType("jsonb")
            .IsRequired();
    }
}
