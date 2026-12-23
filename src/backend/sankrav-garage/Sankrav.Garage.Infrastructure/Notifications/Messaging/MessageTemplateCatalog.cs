using System.Data;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Persistence;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>One published template revision. It belongs to Garage as a whole, not to a workshop.</summary>
public sealed class MessageTemplateRecord
{
    public required string Key { get; init; }

    public required string Locale { get; init; }

    public required string Variant { get; init; }

    public required int Number { get; init; }

    public required MessageTemplate Definition { get; init; }

    public required DateTimeOffset DownloadedAt { get; init; }
}

public sealed class MessageTemplateCatalog(GarageDbContext db, ICustomerMessaging messaging, TimeProvider clock)
    : IMessageTemplateCatalog
{
    public async Task<IReadOnlyList<MessageTemplate>> ListAsync(CancellationToken cancellationToken) =>
        await db.MessageTemplates.AsNoTracking()
            .OrderBy(t => t.Key).ThenBy(t => t.Locale).ThenBy(t => t.Variant).ThenBy(t => t.Number)
            .Select(t => t.Definition)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Replaces the saved copy with what Messages publishes now, so a withdrawn template goes too. When Messages
    /// cannot answer, the saved copy stays as it is.
    /// </summary>
    public async Task<int> DownloadAsync(CancellationToken cancellationToken)
    {
        // Outside the transaction: no lock is held during a network call.
        var templates = await messaging.GetTemplatesAsync(cancellationToken);
        var now = clock.GetUtcNow();

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        // Replicas that start together replace the copy one after the other. Readers are not blocked.
        await db.Database.ExecuteSqlAsync($"LOCK TABLE message_templates IN SHARE ROW EXCLUSIVE MODE", cancellationToken);
        await db.MessageTemplates.ExecuteDeleteAsync(cancellationToken);
        db.MessageTemplates.AddRange(templates.Select(t => new MessageTemplateRecord
        {
            Key = t.Key,
            Locale = t.Locale,
            Variant = t.Variant,
            Number = t.Number,
            Definition = t,
            DownloadedAt = now,
        }));
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return templates.Count;
    }
}
