using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed record Outcome(
    string OutcomeName, AuthSessionResponse? Session = null, string? ReturnPage = null, string? ReturnUrl = null)
{
    public Guid? UserId { get; init; }
    public Guid? WorkshopId { get; init; }

    internal static Outcome Restart => new("restart");
    internal static Outcome Denied => new("access-denied");
    internal static Outcome Unavailable => new("unavailable");
    internal static Outcome SecondFactor => new("second-factor-needed");
}

internal sealed record AdmissionProof(IdentityResult Account, Confirmation Status)
{
    internal bool Strong => Account.Amr.Contains("mfa") && (Account.Amr.Contains("totp") || Account.Amr.Contains("recovery"));
    internal string Name
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(Account.Name) ? Account.Email! : Account.Name;
            return name[..Math.Min(name.Length, 160)];
        }
    }

    internal bool Current(DateTimeOffset now) =>
        Status.Expires > now && Status.Verified > now.AddSeconds(-300) && Account.Exp > now.ToUnixTimeSeconds();

    internal Person NewPerson(DateTimeOffset now)
    {
        var user = StaffUser.FromAccount(Name, Account.Email!, now);
        return new Person(user, new AccountLink
        {
            Id = Guid.NewGuid(),
            StaffUserId = user.Id,
            Issuer = Account.Iss,
            Subject = Account.Sub,
            LinkedAt = now,
            ContactVersion = Status.ContactVersion,
            ProjectedAt = Account.Iat,
        });
    }

    public override string ToString() => nameof(AdmissionProof);
}

internal sealed record CheckedAccount(AdmissionProof? Proof, Outcome? Refusal);

internal sealed class AccountCheck(
    IOptions<IdentityClientOptions> options, IdentitySettings settings,
    IProductIdentityClient client, TimeProvider clock, AccountInbox inbox)
{
    internal async Task<CheckedAccount> CheckAsync(IdentityResult id, CancellationToken ct, bool joining = false)
    {
        if (settings.AdmissionPaused || (joining && !await inbox.ReadyForGrantAsync(client, ct)))
        {
            return new(null, Outcome.Unavailable);
        }

        if (id.Iss != options.Value.Issuer || id.Aud != options.Value.ClientId || id.Exp <= clock.GetUtcNow().ToUnixTimeSeconds())
        {
            return new(null, Outcome.Restart);
        }

        if (id.EmailVerified != true || string.IsNullOrWhiteSpace(id.Email) || id.Email.Length > 254)
        {
            return new(null, new Outcome("email-needed"));
        }

        try
        {
            var status = await ProviderCall.CheckAsync(client, new Binding(id.Sub, id.Sid), id.SecurityRevision, clock, ct);
            return status is null ? new(null, Outcome.Denied) : new(new AdmissionProof(id, status), null);
        }
        catch (AccountUnavailableException)
        {
            return new(null, Outcome.Unavailable);
        }
    }
}

internal sealed record Destination(
    string Page, string Channel = "web", Guid? Installation = null, InvitationEvidence? Invite = null, bool SharedJoin = false);

internal sealed record Person(StaffUser User, AccountLink Link);

internal sealed class Admission(
    GarageDbContext db, AccountState state, ProtectionGate protection,
    IOpaqueTokenPrimitives tokens, IAccessTokenIssuer issuer, TimeProvider clock)
{
    internal async Task<Outcome> AdmitAsync(AdmissionProof proof, Destination target, CancellationToken ct)
    {
        if (target.Invite is null)
        {
            return await SignInAsync(proof, target, ct);
        }

        var refusal = await PrepareJoinAsync(proof, target.Invite, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(proof.Account.Sub, ct);
        if (stream.Quarantined || stream.Uncertain)
        {
            return Outcome.Unavailable;
        }

        var person = await FindOrCreateAsync(proof, ct);
        if (person is null)
        {
            return Outcome.Denied;
        }

        var row = await InvitationAsync(target.Invite, proof, ct);
        if (row is null || !await JoinAsync(person, row, proof, ct))
        {
            return Outcome.Denied;
        }

        // Account handoffs are bound to the exact SID that verified the invitation. On a shared phone
        // finish the join without issuing credentials, then require a new shared-device sign-in.
        if (target.SharedJoin)
        {
            var queued = await state.SignOutAsync(person.Link, proof.Account.Sid, clock.GetUtcNow(), ct);
            await tx.CommitAsync(ct);
            if (queued)
            {
                await state.DeliverAfterCommitAsync(person.Link.Subject, proof.Account.Sid, ct);
            }

            return new Outcome("joined") { UserId = person.User.Id, WorkshopId = row.WorkshopId };
        }

        var result = await IssueAsync(person, proof, target, row.WorkshopId, ct);
        if (result.Session is not null)
        {
            await tx.CommitAsync(ct);
        }

        return result;
    }

    private async Task<Outcome> SignInAsync(AdmissionProof proof, Destination target, CancellationToken ct)
    {
        await using var connection = await state.OpenAsync(ct);
        var committed = false;
        try
        {
            var read = await AdmissionBatch.ReadAsync(connection, proof, clock, ct);
            if (read is null)
            {
                return Outcome.Denied;
            }

            var active = read.Memberships.Count == 1 ? read.Memberships[0] : null;
            if (active?.Role == WorkshopRole.Owner && !proof.Strong)
            {
                // No credentials until verification. Match the same person on the return trip.
                return Outcome.SecondFactor with { UserId = read.Person.User.Id };
            }

            var now = clock.GetUtcNow();
            if (!proof.Current(now))
            {
                return Outcome.Restart;
            }

            var (session, token) = CreateSession(read.Person, proof, target, active, now);
            await AdmissionBatch.SaveAsync(connection, read, session, ct);
            committed = true;
            var issued = new SessionIssueResult(read.Person.User, session, active, read.Memberships);
            return new("signed-in", AuthResponseFactory.Create(issued, token.Plaintext, issuer, now), target.Page);
        }
        catch (AccountUnavailableException)
        {
            return Outcome.Unavailable;
        }
        finally
        {
            if (!committed && connection.State == System.Data.ConnectionState.Open)
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
    }

    private (StaffSession Session, OpaqueToken Token) CreateSession(
        Person person, AdmissionProof proof, Destination target, WorkshopSummaryDto? active, DateTimeOffset now)
    {
        var (user, link) = person;
        var token = tokens.CreateToken();
        var account = proof.Account;
        var session = StaffSession.Create(new SessionCreateInput(user.Id, active?.WorkshopId, user.SecurityVersion,
            token.Hash, now.AddDays(14)), now).Bind(new ProviderProof(link.Id, account.Sid, account.SecurityRevision,
                proof.Status.Verified, proof.Status.Expires, proof.Strong, target.Channel, target.Installation));
        return (session, token);
    }

    private async Task<Person?> FindOrCreateAsync(AdmissionProof proof, CancellationToken ct)
    {
        var id = proof.Account;
        var now = clock.GetUtcNow();
        if (!proof.Current(now) || await state.BlockedAsync(id.Sub, id.Sid, ct))
        {
            return null;
        }

        var link = await db.Set<AccountLink>().Where(l => l.Issuer == id.Iss && l.Subject == id.Sub)
            .ForUpdate().LockSingleOrDefaultAsync(db, ct);
        if (link is null)
        {
            var (created, newLink) = proof.NewPerson(now);
            link = newLink;
            db.Add(created);
            db.Add(link);
            await db.SaveChangesAsync(ct);
            await protection.QueueLinkAsync(link.Id, ct);
            return new(created, link);
        }

        var user = await db.StaffUsers.Where(u => u.Id == link.StaffUserId).ForUpdate().LockSingleOrDefaultAsync(db, ct);
        if (link.Retired || user is not { IsActive: true, CentrallyBlocked: false }
            || user.MinimumRevision > id.SecurityRevision || link.ContactVersion > proof.Status.ContactVersion)
        {
            return null;
        }

        if (id.Iat >= link.ProjectedAt)
        {
            user.Project(proof.Name, id.Email!, now);
            link.ContactVersion = proof.Status.ContactVersion;
            link.ProjectedAt = id.Iat;
            await db.SaveChangesAsync(ct);
        }

        return user.EmailVerified ? new(user, link) : null;
    }

    private async Task<Outcome> IssueAsync(Person person, AdmissionProof proof, Destination target, Guid selected, CancellationToken ct)
    {
        var (user, link) = person;
        await state.UserScopeAsync(user.Id, ct);
        var workshops = await MembershipsAsync(user, ct);
        var active = workshops.Find(w => w.WorkshopId == selected);
        if (active is null)
        {
            return Outcome.Denied;
        }

        if (active.Role == WorkshopRole.Owner && !proof.Strong)
        {
            return Outcome.SecondFactor;
        }

        var now = clock.GetUtcNow();
        var (session, token) = CreateSession(person, proof, target, active, now);
        var account = proof.Account;
        await db.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, active?.WorkshopId.ToString("D") ?? "", ct);
        if (!await BindAsync(link, account, ct))
        {
            return Outcome.Denied;
        }

        db.Add(session);
        await db.SaveChangesAsync(ct);
        var issued = new SessionIssueResult(user, session, active, workshops);
        return new("signed-in", AuthResponseFactory.Create(issued, token.Plaintext, issuer, now), target.Page);
    }

    private Task<List<WorkshopSummaryDto>> MembershipsAsync(StaffUser user, CancellationToken ct) =>
        (from m in db.WorkshopMembers.AsNoTracking()
         join w in db.Workshops.AsNoTracking() on m.WorkshopId equals w.Id
         where m.StaffUserId == user.Id && m.Status == MembershipStatus.Active
         orderby w.Name
         select new WorkshopSummaryDto(w.Id, w.Name, m.Role, m.Id, w.TimeZone)).ToListAsync(ct);

    private async Task<bool> BindAsync(AccountLink link, IdentityResult account, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({account.Sid},1104))", ct);
        var bound = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_bindings VALUES({link.Issuer},{account.Sid},{link.Subject})
            ON CONFLICT(issuer,sid) DO NOTHING
            """, ct);
        if (bound == 0 && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM identity_bindings WHERE issuer={link.Issuer}
                AND sid={account.Sid} AND subject={link.Subject}) AS "Value"
            """).SingleAsync(ct))
        {
            return false;
        }

        return true;
    }

    private async Task<Outcome?> PrepareJoinAsync(AdmissionProof proof, InvitationEvidence evidence, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(proof.Account.Sub, ct);
        if (stream.Uncertain || stream.Quarantined)
        {
            return Outcome.Unavailable;
        }

        var row = await InvitationAsync(evidence, proof, ct);
        if (row is null)
        {
            return Outcome.Denied;
        }

        if (row.Role == WorkshopRole.Owner && !proof.Strong)
        {
            return Outcome.SecondFactor;
        }

        var person = await FindOrCreateAsync(proof, ct);
        if (person is null || row.AcceptedByUserId is { } accepted && accepted != person.User.Id)
        {
            return Outcome.Denied;
        }

        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return await protection.EnsureAsync(person.Link, ct) ? null : Outcome.Unavailable;
    }

    private async Task<StaffInvitation?> InvitationAsync(InvitationEvidence evidence, AdmissionProof proof, CancellationToken ct)
    {
        var account = proof.Account;
        var offer = evidence.Invitation.Offer;
        var now = clock.GetUtcNow();
        if (evidence.Issuer != account.Iss || evidence.Subject != account.Sub || evidence.Sid != account.Sid
            || evidence.SecurityRevision != account.SecurityRevision || evidence.ContactVersion != proof.Status.ContactVersion
            || evidence.Expires <= now || !Guid.TryParseExact(offer.Workspace, "D", out var workshop))
        {
            return null;
        }

        await db.SetLocalConfigAsync(PostgresSessionSettings.WorkshopIdSetting, offer.Workspace, ct);
        var row = await db.StaffInvitations.Where(i => i.Id == offer.InvitationId && i.WorkshopId == workshop)
            .ForUpdate().LockSingleOrDefaultAsync(db, ct);
        return row is not null && row.Version == offer.Version && row.ChallengeId == evidence.Invitation.ChallengeId
            && row.EmailNormalized == StaffUser.NormalizeEmail(account.Email!) && row.RevokedAt is null && row.ExpiresAt > now ? row : null;
    }

    private async Task<bool> JoinAsync(Person person, StaffInvitation row, AdmissionProof proof, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (row.Role == WorkshopRole.Owner && !proof.Strong || !await protection.MarkAsync(person.Link.Id, now, ct))
        {
            return false;
        }

        if (row.AcceptedAt.HasValue)
        {
            return row.AcceptedByUserId == person.User.Id;
        }

        if (await db.WorkshopMembers.AnyAsync(m => m.StaffUserId == person.User.Id && m.WorkshopId == row.WorkshopId
            && m.Status == MembershipStatus.Active, ct) || row.Accept(person.User.Id, now).IsError)
        {
            return false;
        }

        db.Add(WorkshopMember.Create(row.WorkshopId, person.User.Id, row.Role, now));
        await db.Database.ExecuteSqlAsync($"INSERT INTO identity_join_audit VALUES({row.Id},{person.Link.Id},{now})", ct);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
