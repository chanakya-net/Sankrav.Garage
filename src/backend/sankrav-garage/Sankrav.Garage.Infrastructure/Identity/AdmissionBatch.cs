using Npgsql;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;

// The browser store spends the ticket in one trip. Normal web and native admission then use two
// parameterized batches on the same dedicated connection. BEGIN and COMMIT travel with those batches.
// Closing the connection on refusal or error rolls back the transaction, including all LOCAL settings.
internal static class AdmissionBatch
{
    internal sealed record ReadResult(bool New, Person Person, List<WorkshopSummaryDto> Memberships);
    private static void Add(NpgsqlBatch batch, string sql, params object?[] values)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        batch.BatchCommands.Add(command);
    }

    internal static async Task<ReadResult?> ReadAsync(
        NpgsqlConnection connection, AdmissionProof proof, TimeProvider clock, CancellationToken ct)
    {
        var id = proof.Account;
        await using var batch = new NpgsqlBatch(connection);
        Add(batch, "BEGIN");
        Add(batch, "SET LOCAL lock_timeout='5s'");
        Add(batch, """
            INSERT INTO identity_streams(issuer,position,uncertain,quarantined)
            VALUES($1,0,false,false) ON CONFLICT DO NOTHING
            """, id.Iss);
        Add(batch, "SELECT quarantined FROM identity_streams WHERE issuer=$1 FOR SHARE", id.Iss);
        Add(batch, "SELECT pg_advisory_xact_lock(hashtextextended($1,1103))", id.Sub);
        Add(batch, "SELECT pg_advisory_xact_lock(hashtextextended($1,1104))", id.Sid);
        Add(batch, """
            SELECT EXISTS(SELECT FROM identity_tombstones WHERE issuer=$1 AND subject IN ('',$2) AND sid=$3)
                OR EXISTS(SELECT FROM identity_bindings WHERE issuer=$1 AND subject<>$2 AND sid=$3)
            """, id.Iss, id.Sub, id.Sid);
        Add(batch, """
            SELECT l.id,u.id,u.security_version,l.retired,u.is_active,u.centrally_blocked,u.minimum_revision,
                l.contact_version,l.projected_at,u.phone,u.display_name,u.email,u.email_verified,
                set_config('app.staff_user_id',u.id::text,true)
            FROM identity_links l JOIN staff_users u ON u.id=l.staff_user_id
            WHERE l.issuer=$1 AND l.subject=$2 FOR UPDATE OF l,u
            """, id.Iss, id.Sub);
        Add(batch, """
            SELECT m.workshop_id,w.name,m.role,m.id,w.time_zone
            FROM workshop_members m JOIN workshops w ON m.workshop_id=w.id
            WHERE m.staff_user_id=nullif(current_setting('app.staff_user_id',true),'')::uuid AND m.status='Active'
            ORDER BY w.name FOR SHARE OF w,m
            """);

        await using var reader = await batch.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.GetBoolean(0))
        {
            throw new AccountUnavailableException();
        }

        await reader.NextResultAsync(ct);
        await reader.NextResultAsync(ct);
        await reader.NextResultAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.GetBoolean(0))
        {
            return null;
        }

        await reader.NextResultAsync(ct);
        var existing = await reader.ReadAsync(ct);
        var now = clock.GetUtcNow();
        if (!proof.Current(now) || existing && !Allowed(reader, proof))
        {
            return null;
        }

        var person = existing ? Project(reader, proof, now) : proof.NewPerson(now);
        var memberships = new List<WorkshopSummaryDto>();
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            memberships.Add(new(reader.GetGuid(0), reader.GetString(1), Enum.Parse<WorkshopRole>(reader.GetString(2)),
                reader.GetGuid(3), reader.GetString(4)));
        }

        return new(!existing, person, memberships);
    }

    private static bool Allowed(NpgsqlDataReader row, AdmissionProof proof) =>
        !row.GetBoolean(3) && row.GetBoolean(4) && !row.GetBoolean(5) && row.GetInt64(6) <= proof.Account.SecurityRevision
        && row.GetInt64(7) <= proof.Status.ContactVersion
        && (row.GetInt64(8) <= proof.Account.Iat || row.GetBoolean(12) && row.GetInt64(7) == proof.Status.ContactVersion);

    private static Person Project(NpgsqlDataReader row, AdmissionProof proof, DateTimeOffset now)
    {
        var id = proof.Account;
        var older = row.GetInt64(8) > id.Iat;
        var name = older || string.IsNullOrWhiteSpace(id.Name) ? row.GetString(10) : proof.Name;
        var email = older ? row.GetString(11) : id.Email!;
        var user = StaffUser.ProjectAccount(row.GetGuid(1), row.GetInt64(2), name, email,
            row.IsDBNull(9) ? null : row.GetString(9), now);
        return new Person(user, new AccountLink
        {
            Id = row.GetGuid(0),
            StaffUserId = user.Id,
            Issuer = id.Iss,
            Subject = id.Sub,
            ContactVersion = proof.Status.ContactVersion,
            ProjectedAt = Math.Max(row.GetInt64(8), id.Iat),
        });
    }

    internal static async Task SaveAsync(
        NpgsqlConnection connection, ReadResult result, StaffSession session, CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(connection);
        var (user, link) = result.Person;
        if (result.New)
        {
            Add(batch, """
                INSERT INTO staff_users(id,display_name,email,email_normalized,email_verified,phone_verified,
                  security_version,is_active,created_at,updated_at,centrally_blocked,minimum_revision)
                VALUES($1,$2,$3,$4,true,false,$5,true,$6,$6,false,0)
                """, user.Id, user.DisplayName, user.Email, user.EmailNormalized, user.SecurityVersion, user.CreatedAt);
            Add(batch, """
                INSERT INTO identity_links(id,staff_user_id,issuer,subject,linked_at,retired,profile_version,contact_version,projected_at)
                VALUES($1,$2,$3,$4,$5,false,0,$6,$7)
                """, link.Id, user.Id, link.Issuer, link.Subject, link.LinkedAt, link.ContactVersion, link.ProjectedAt);
            Add(batch, """
                INSERT INTO identity_signals(link_id,kind,id,due) VALUES($1,'LinkEstablished',$2,$3)
                """, link.Id, Guid.NewGuid(), link.LinkedAt);
        }
        else
        {
            Add(batch, """
                UPDATE staff_users SET display_name=$2,email=$3,email_normalized=$4,email_verified=true,updated_at=$5 WHERE id=$1
                """, user.Id, user.DisplayName, user.Email, user.EmailNormalized, user.UpdatedAt);
            Add(batch, "UPDATE identity_links SET contact_version=$2,projected_at=$3 WHERE id=$1",
                link.Id, link.ContactVersion, link.ProjectedAt);
        }

        Add(batch, """
            INSERT INTO identity_bindings VALUES($1,$2,$3) ON CONFLICT DO NOTHING
            """, link.Issuer, session.ProviderSid, link.Subject);
        Add(batch, "SELECT set_config('app.staff_user_id',$1,true),set_config('app.workshop_id',$2,true)",
            user.Id.ToString("D"), session.WorkshopId?.ToString("D") ?? "");
        Add(batch, """
            INSERT INTO staff_sessions(id,family_id,staff_user_id,workshop_id,security_version,refresh_hash,
                expires_at,created_at,identity_link_id,provider_sid,provider_revision,status_verified_at,
                provider_expires_at,second_factor,channel,installation_id)
            VALUES($1,$1,$2,$3::uuid,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15::uuid)
            """, session.Id, user.Id, session.WorkshopId, user.SecurityVersion, Convert.FromHexString(session.RefreshHash),
            session.ExpiresAt, session.CreatedAt, link.Id, session.ProviderSid, session.ProviderRevision,
            session.StatusVerifiedAt, session.ProviderExpiresAt, session.SecondFactor, session.Channel, session.InstallationId);
        Add(batch, "COMMIT");
        await batch.ExecuteNonQueryAsync(ct);
    }
}
