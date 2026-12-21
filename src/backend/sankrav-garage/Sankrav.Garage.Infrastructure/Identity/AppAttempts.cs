using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Identity.Client;

namespace Sankrav.Garage.Infrastructure.Identity;

public sealed record AppStart(
    string Channel, string Challenge, Guid InstallationId, bool ForceFresh, bool SharedDevice = false, bool RequireMfa = false)
{
    public override string ToString() => nameof(AppStart);
}

public sealed record AppFinish(string Attempt, string ReturnCode, string Verifier, Guid InstallationId)
{
    public override string ToString() => nameof(AppFinish);
}

internal sealed record AppRedirect(string Attempt, string SignInUrl, DateTimeOffset ExpiresAt, string AccountPortal)
{
    public override string ToString() => nameof(AppRedirect);
}

internal sealed record AppBinding(DateTimeOffset Expires, bool ForceFresh, bool SharedDevice, bool RequireMfa);

internal sealed class AppCorrelation
{
    internal const string SharedJoin = "shared-join";
    internal string Start { get; set; } = "";
    internal string Completed { get; set; } = "";
}

internal sealed class AppAttempts(
    GarageDbContext db, IdentitySettings settings, IOptions<IdentityClientOptions> options,
    TimeProvider clock, IDataProtectionProvider provider, IOpaqueTokenPrimitives tokens)
{
    internal const string Cookie = "__Host-garage-app-attempt";
    private readonly IDataProtector _protector = provider.CreateProtector("Garage.AppReturn.v1", options.Value.ClientId);
    private sealed record Staged(string Payload, string Channel, bool RequireMfa);

    internal static bool Valid(string? value) =>
        value is { Length: 43 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal async Task<AppRedirect?> StartAsync(AppStart request, CancellationToken ct)
    {
        if (request.Channel is null || !settings.Channels.ContainsKey(request.Channel)
            || !Valid(request.Challenge) || request.InstallationId == Guid.Empty)
        {
            return null;
        }

        var handle = tokens.CreateToken(32);
        var expires = clock.GetUtcNow().AddMinutes(5);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO identity_app_attempts(handle,challenge,channel,installation,fresh,expires,shared_device,require_mfa)
            VALUES({handle.Hash},{request.Challenge},{request.Channel},{request.InstallationId},
              {request.ForceFresh || request.SharedDevice},{expires},{request.SharedDevice},{request.RequireMfa})
            """, ct);
        var url = $"{options.Value.PublicOrigin}/app-sign-in?attempt={handle.Plaintext}";
        return new(handle.Plaintext, url, expires, options.Value.Issuer);
    }

    internal async Task<AppBinding?> BindAsync(string handle, CancellationToken ct)
    {
        if (!Valid(handle))
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var results = await db.Database.SqlQuery<AppBinding>($"""
            UPDATE identity_app_attempts SET bound={now}
            WHERE handle={tokens.HashToken(handle)} AND bound IS NULL AND consumed IS NULL AND expires>{now}
            RETURNING expires AS expires,fresh AS force_fresh,shared_device,require_mfa
            """).ToListAsync(ct);
        return results.SingleOrDefault();
    }

    internal async Task<Outcome> StageAsync(string? handle, string binding, CheckedAccount result, CancellationToken ct)
    {
        if (!Valid(handle))
        {
            return Outcome.Restart;
        }

        var hash = tokens.HashToken(handle!);
        if (binding != hash && binding != hash + "!" && binding != hash + "+")
        {
            return Outcome.Restart;
        }

        var now = clock.GetUtcNow();
        var code = tokens.CreateToken(32);
        var protectedResult = _protector.CreateProtector(hash).Protect(JsonSerializer.Serialize(result));
        var channels = await db.Database.SqlQuery<string>($"""
            UPDATE identity_app_attempts SET code={code.Hash},payload={protectedResult},staged_until=least(expires,{now.AddMinutes(1)})
            WHERE handle={hash} AND bound IS NOT NULL AND consumed IS NULL AND expires>{now} AND code IS NULL
              AND (NOT fresh OR {binding != hash}) AND (NOT shared_device OR {binding == hash + "!"})
            RETURNING channel AS "Value"
            """).ToListAsync(ct);
        if (channels.SingleOrDefault() is not { } name || !settings.Channels.TryGetValue(name, out var channel))
        {
            return Outcome.Restart;
        }

        return new Outcome("app-return", ReturnUrl: $"{channel.ReturnLink}#{code.Plaintext}");
    }

    internal async Task<Outcome> FinishAsync(AppFinish request, Admission admission, AccountCheck check, CancellationToken ct)
    {
        if (!Valid(request.Attempt))
        {
            return Outcome.Restart;
        }

        var hash = tokens.HashToken(request.Attempt);
        var code = Valid(request.ReturnCode) ? tokens.HashToken(request.ReturnCode) : "";
        var challenge = Valid(request.Verifier)
            ? Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Verifier))) : "";
        var now = clock.GetUtcNow();
        var rows = await db.Database.SqlQuery<Staged>($"""
            WITH old AS (
                SELECT * FROM identity_app_attempts WHERE handle={hash} AND consumed IS NULL FOR UPDATE
            ), spent AS (
                UPDATE identity_app_attempts a SET consumed={now},payload=NULL,code=NULL,challenge=''
                FROM old WHERE a.handle=old.handle RETURNING old.*
            )
            SELECT payload,channel,require_mfa FROM spent WHERE code={code}
              AND challenge={challenge} AND installation={request.InstallationId} AND bound IS NOT NULL
              AND staged_until>{now} AND expires>{now}
            """).ToListAsync(ct);
        if (rows.SingleOrDefault() is not { } row || !settings.Channels.ContainsKey(row.Channel))
        {
            return Outcome.Restart;
        }

        try
        {
            var staged = JsonSerializer.Deserialize<CheckedAccount>(_protector.CreateProtector(hash).Unprotect(row.Payload))!;
            if (staged.Proof is null)
            {
                return staged.Refusal ?? Outcome.Restart;
            }

            var current = await check.CheckAsync(staged.Proof.Account, ct);
            if (current.Proof?.Status.ContactVersion != staged.Proof.Status.ContactVersion)
            {
                return current.Refusal ?? Outcome.Restart;
            }

            // The browser can request a stronger sign-in, but cannot weaken the native attempt.
            if (row.RequireMfa && !current.Proof.Strong)
            {
                return Outcome.SecondFactor;
            }

            return await admission.AdmitAsync(current.Proof, new Destination("/app", row.Channel, request.InstallationId), ct);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return Outcome.Restart;
        }
    }
}
