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

    /// <summary>
    /// Identity confirms an invitation only for the account that owns the invited, verified address, and sends no
    /// name or email with it. Use the address that Garage invited.
    /// </summary>
    internal AdmissionProof Invited(string email) => this with { Account = Account with { Email = email, EmailVerified = true } };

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

        if (!joining && (id.EmailVerified != true || string.IsNullOrWhiteSpace(id.Email) || id.Email.Length > 254))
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

        var prepared = await PrepareJoinAsync(proof, target.Invite, ct);
        if (prepared.Proof is null)
        {
            return prepared.Refusal!;
        }

        proof = prepared.Proof;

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

        // The invitation proves membership only and carries no name. An ordinary sign-in opens the workshop next.
        // On a shared phone, first end the session that verified the invitation.
        var queued = target.SharedJoin && await state.SignOutAsync(person.Link, proof.Account.Sid, clock.GetUtcNow(), ct);
        await tx.CommitAsync(ct);
        if (queued)
        {
            await state.DeliverAfterCommitAsync(person.Link.Subject, proof.Account.Sid, ct);
        }

        return new Outcome("joined") { UserId = person.User.Id, WorkshopId = row.WorkshopId };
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
            user.Project(string.IsNullOrWhiteSpace(id.Name) ? user.DisplayName : proof.Name, id.Email!, now);
            link.ContactVersion = proof.Status.ContactVersion;
            link.ProjectedAt = id.Iat;
            await db.SaveChangesAsync(ct);
        }

        return user.EmailVerified ? new(user, link) : null;
    }

    private async Task<CheckedAccount> PrepareJoinAsync(AdmissionProof proof, InvitationEvidence evidence, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await state.LockAsync(proof.Account.Sub, ct);
        if (stream.Uncertain || stream.Quarantined)
        {
            return new(null, Outcome.Unavailable);
        }

        var row = await InvitationAsync(evidence, proof, ct);
        if (row is null)
        {
            return new(null, Outcome.Denied);
        }

        if (row.Role == WorkshopRole.Owner && !proof.Strong)
        {
            return new(null, Outcome.SecondFactor);
        }

        var invited = proof.Invited(row.Email);
        var person = await FindOrCreateAsync(invited, ct);
        if (person is null || row.AcceptedByUserId is { } accepted && accepted != person.User.Id)
        {
            return new(null, Outcome.Denied);
        }

        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return await protection.EnsureAsync(person.Link, ct) ? new(invited, null) : new(null, Outcome.Unavailable);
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
            && row.RevokedAt is null && row.ExpiresAt > now ? row : null;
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
