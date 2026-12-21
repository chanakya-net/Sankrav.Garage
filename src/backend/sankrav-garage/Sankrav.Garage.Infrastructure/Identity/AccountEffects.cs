using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed class AccountEffects(GarageDbContext db, AccountState state, TimeProvider clock)
{
    private Task<AccountLink?> FindAsync(string subject, CancellationToken ct) =>
        db.Set<AccountLink>().AsNoTracking().SingleOrDefaultAsync(l => l.Subject == subject && l.Issuer == state.Issuer, ct);

    internal async Task RevokeAsync(string subject, string? sid, CancellationToken ct)
    {
        if (await FindAsync(subject, ct) is { } link)
        {
            await state.RevokeAsync(link, sid, null, clock.GetUtcNow(), ct);
        }
    }

    internal async Task ApplyAsync(LifecycleEvent item, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var payload = EventPayloads.Read(item);
        if (payload is SessionRevokedPayload session)
        {
            await state.RememberAsync(item.Sub, session.Sid, now, ct);
            await RevokeAsync(item.Sub, session.Sid, ct);
            return;
        }

        if (payload is DeletionReviewPayload review)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO identity_reviews VALUES({state.Issuer},{item.Sub},{review.CaseId},{now}) ON CONFLICT DO NOTHING
                """, ct);
            return;
        }

        if (await FindAsync(item.Sub, ct) is not { } link)
        {
            return;
        }

        switch (payload)
        {
            case RevisionPayload revision:
                await RevisionAsync(link, item.Type, revision.Revision, ct);
                break;
            case ContactVersionPayload contact:
                await ContactAsync(link, contact.ContactVersion, ct);
                break;
            case ProfileVersionPayload profile:
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE identity_links SET profile_version=greatest(profile_version,{profile.ProfileVersion}) WHERE id={link.Id}
                    """, ct);
                break;
        }
    }

    internal async Task ReconcileAsync(Change change, CancellationToken ct)
    {
        if (change.RevokedSid is { } sid)
        {
            await state.RememberAsync(change.Sub, sid, clock.GetUtcNow(), ct);
            await RevokeAsync(change.Sub, sid, ct);
        }

        if (await FindAsync(change.Sub, ct) is { } link)
        {
            await RevisionAsync(link, change.Active ? "AccountEnabled" : "AccountDisabled", change.Revision, ct);
            await ContactAsync(link, change.ContactVersion, ct);
        }
    }

    private async Task ContactAsync(AccountLink link, long version, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""
            WITH changed AS (
              UPDATE identity_links SET contact_version={version}
              WHERE id={link.Id} AND contact_version<{version} RETURNING staff_user_id
            ) UPDATE staff_users SET email_verified=false WHERE id IN (SELECT staff_user_id FROM changed)
            """, ct);
    }

    private async Task RevisionAsync(AccountLink link, string kind, long revision, CancellationToken ct)
    {
        var disabled = kind is "AccountDisabled" or "AccountClosed";
        if (kind == "AccountClosed")
        {
            await db.Database.ExecuteSqlAsync($"UPDATE identity_links SET retired=true WHERE id={link.Id}", ct);
        }

        await db.Database.ExecuteSqlAsync($"""
            UPDATE staff_users SET minimum_revision=greatest(minimum_revision,{revision}),
                centrally_blocked=CASE WHEN {disabled} THEN true
                  WHEN {kind}='AccountEnabled' AND minimum_revision<={revision} THEN false ELSE centrally_blocked END
            WHERE id={link.StaffUserId}
            """, ct);
        await state.RevokeAsync(link, null, disabled ? null : revision, clock.GetUtcNow(), ct);
    }
}
