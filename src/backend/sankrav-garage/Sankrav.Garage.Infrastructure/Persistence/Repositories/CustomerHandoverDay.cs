using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// The handover day the customer has in mind: the first day the job had, or the day of the last message about a delay
/// that reached them. Changes that no message told them about do not count. Clearing the date starts all over.
/// </summary>
/// <param name="Day">The day the customer expects.</param>
/// <param name="Since">When the job last got a first date after having none. Older messages say nothing about it.</param>
/// <param name="Unsettled">Later days in messages that left, or may have, without news of what became of them.</param>
/// <param name="LastMove">When the job got the day it has now.</param>
/// <param name="MovedBy">Who chose that day.</param>
internal sealed record CustomerHandoverDay(
    DateOnly Day, DateTimeOffset? Since, IReadOnlyList<DateOnly> Unsettled, DateTimeOffset LastMove, Guid? MovedBy)
{
    private const string HandoverField = "expectedHandover";

    /// <summary>Null when the date never changed, or the job has none.</summary>
    public static async Task<CustomerHandoverDay?> FindAsync(
        GarageDbContext dbContext,
        Job job,
        string? phone,
        JobMessage? except,
        CancellationToken cancellationToken)
    {
        var events = await dbContext.JobEvents.AsNoTracking()
            .Where(e => e.WorkshopId == job.WorkshopId && e.JobId == job.Id && e.Kind == JobEventKind.IntakeChanged)
            .OrderBy(e => e.At)
            .ToListAsync(cancellationToken);
        var moves = events
            .SelectMany(e => e.Changes
                .Where(c => c.Field == HandoverField)
                .Select(c => (e.At, e.MemberId, From: ParseDay(c.From), To: ParseDay(c.To))))
            .ToList();
        var cleared = moves.FindLastIndex(m => m.To is null);
        if (cleared == moves.Count - 1)
        {
            return null;
        }

        var first = moves[cleared + 1];
        DateTimeOffset? since = cleared < 0 ? null : moves[cleared].At;
        var exceptId = except?.Id;
        var before = except?.RequestedAt;
        var messages = await dbContext.JobMessages.AsNoTracking()
            .Where(m => m.WorkshopId == job.WorkshopId && m.JobId == job.Id && m.RecipientPhone == phone && m.HandoverDate != null
                && m.Id != exceptId && m.Status != JobMessageStatus.Failed
                && (since == null || m.RequestedAt > since) && (before == null || m.RequestedAt <= before))
            .OrderByDescending(m => m.RequestedAt)
            .Select(m => new
            {
                Day = m.HandoverDate!.Value,
                m.Status,
                IsUnsent = m.Attempts == m.HeldBack,
                IsFollowed = m.NextActionAt != null,
            })
            .ToListAsync(cancellationToken);
        var unsettled = messages
            .Where(m => (m.Status == JobMessageStatus.Waiting && !m.IsUnsent)
                || m.Status == JobMessageStatus.Queued
                || (m.Status == JobMessageStatus.Unconfirmed && m.IsFollowed))
            .Select(m => m.Day)
            .ToList();
        var told = messages.Find(m => m.Status is JobMessageStatus.Sent or JobMessageStatus.Delivered or JobMessageStatus.Read
            || (m.Status == JobMessageStatus.Unconfirmed && !m.IsFollowed));
        return new CustomerHandoverDay(told?.Day ?? first.From ?? first.To!.Value, since, unsettled, moves[^1].At, moves[^1].MemberId);
    }

    private static DateOnly? ParseDay(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
