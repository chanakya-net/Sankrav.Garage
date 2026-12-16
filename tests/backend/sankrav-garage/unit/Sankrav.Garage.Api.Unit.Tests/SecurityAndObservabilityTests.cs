using System.Diagnostics;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Observability;
using Sankrav.Garage.Infrastructure.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class SecurityAndObservabilityTests
{
    [Fact]
    public void PasswordHashing_And_OpaqueTokens_AreSecureAndConstantTime()
    {
        var hasher = new BcryptPasswordHashing(workFactor: 4);
        var hash = hasher.Hash("MySecretPass123!");
        Assert.True(hasher.Verify("MySecretPass123!", hash));
        Assert.False(hasher.Verify("WrongPass", hash));
        Assert.False(hasher.Verify("", hash));
        Assert.False(hasher.Verify("MySecretPass123!", "not-a-valid-bcrypt-salt"));

        var tokens = new OpaqueTokenPrimitives();
        var t1 = tokens.CreateToken();
        var t2 = tokens.CreateToken();
        Assert.NotEqual(t1.Plaintext, t2.Plaintext);
        Assert.Equal(nameof(OpaqueToken), t1.ToString());
        Assert.DoesNotContain(t1.Plaintext, t1.ToString(), StringComparison.Ordinal);
        Assert.Equal(t1.Hash, tokens.HashToken(t1.Plaintext));
        Assert.True(tokens.FixedTimeEqualsHex(t1.Hash, tokens.HashToken(t1.Plaintext)));
        Assert.False(tokens.FixedTimeEqualsHex(t1.Hash, t2.Hash));
        Assert.False(tokens.FixedTimeEqualsHex(t1.Hash, "not-hex!!"));

        var code = tokens.CreateNumericCode(6);
        Assert.Equal(6, code.Length);
        Assert.All(code, ch => Assert.True(char.IsAsciiDigit(ch)));
        var userId = Guid.NewGuid();
        var h1 = tokens.HashVerificationCode(userId, VerificationPurpose.EmailVerification, code);
        var h2 = tokens.HashVerificationCode(userId, VerificationPurpose.PasswordReset, code);
        Assert.NotEqual(h1, h2);
    }

    [Fact]
    public void JwtIssuer_And_SessionClaimsReader_RoundTripScopedAndUnscopedClaims()
    {
        var options = Options.Create(new JwtOptions
        {
            Issuer = "sankrav-garage",
            Audience = "sankrav-garage-pwa",
            SigningKey = "unit-test-signing-key-at-least-32-characters-long",
            AccessTokenMinutes = 15,
        });

        var issuer = new JwtAccessTokenIssuer(options);
        var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        var sid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var memberId = Guid.NewGuid();

        var issued = issuer.Issue(
            new AccessTokenInput(sid, uid, "Asha", "asha@garage.in", 3, wsId, WorkshopRole.Owner, memberId),
            now);
        Assert.Equal(now.AddMinutes(15), issued.ExpiresAt);
        Assert.NotEmpty(issued.AccessToken);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(GarageClaimTypes.Subject, uid.ToString("D")),
            new Claim(GarageClaimTypes.SessionId, sid.ToString("D")),
            new Claim(GarageClaimTypes.SecurityVersion, "3"),
            new Claim(GarageClaimTypes.WorkshopId, wsId.ToString("D")),
            new Claim(GarageClaimTypes.WorkshopRole, nameof(WorkshopRole.Owner)),
        ],
        "Bearer"));

        Assert.True(SessionClaimsReader.TryRead(principal, out var claims));
        Assert.Equal(sid, claims!.SessionId);
        Assert.Equal(uid, claims.StaffUserId);
        Assert.Equal(3, claims.SecurityVersion);
        Assert.Equal(wsId, claims.WorkshopId);
        Assert.Equal(WorkshopRole.Owner, claims.WorkshopRole);

        var broken = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(GarageClaimTypes.Subject, uid.ToString("D")),
            new Claim(GarageClaimTypes.SessionId, sid.ToString("D")),
            new Claim(GarageClaimTypes.SecurityVersion, "1"),
            new Claim(GarageClaimTypes.WorkshopId, wsId.ToString("D")),
        ],
        "Bearer"));
        Assert.False(SessionClaimsReader.TryRead(broken, out _));
        Assert.False(SessionClaimsReader.TryRead(new ClaimsPrincipal(), out _));
    }

    [Fact]
    public void LogEventRedactor_StripsExceptionsSecretsAndPii()
    {
        var captured = new List<LogEvent>();
        var sink = new DelegatingSink(captured.Add);
        var redactor = new LogEventRedactor(maskPersonalData: true);

        using var logger = new LoggerConfiguration()
            .WriteTo.Redacted(redactor, s => s.Sink(sink))
            .CreateLogger();

        logger.Error(
            new InvalidOperationException("password=TopSecret999"),
            "Auth failed for {Email} token={AccessToken} header={Header} url={Url}",
            "asha@garage.in",
            "eyJhbGciOiJIUzI1NiJ9.secretpayload.sig",
            "Bearer abcdefghijklmnopqrstuvwxyz123456",
            "https://garage.local/accept?token=secretInviteTok&code=654321");

        var ev = Assert.Single(captured);
        Assert.Null(ev.Exception);
        Assert.True(ev.Properties.ContainsKey("ExceptionTypes"));
        var rendered = ev.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.DoesNotContain("TopSecret999", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("asha@garage.in", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("secretpayload", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwxyz123456", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("secretInviteTok", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("654321", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void SafeSpanProcessor_StripsSqlAndExceptionTags()
    {
        using var processor = new SafeSpanProcessor();
        using var activity = new Activity("db-query");
        activity.Start();
        activity.SetStatus(ActivityStatusCode.Error, "SELECT * FROM staff_users WHERE password='secret'");
        activity.SetTag("db.statement", "SELECT 1");
        activity.SetTag("db.query.text", "SELECT 2");
        activity.SetTag("db.query.parameter.p0", "secret-val");
        activity.SetTag("exception.message", "boom secret");
        activity.SetTag("exception.stacktrace", "at File.cs:10");
        activity.SetTag("http.route", "/api/auth/sign-in");

        processor.OnEnd(activity);

        Assert.Equal(string.Empty, activity.StatusDescription);
        Assert.Null(activity.GetTagItem("db.statement"));
        Assert.Null(activity.GetTagItem("db.query.text"));
        Assert.Null(activity.GetTagItem("db.query.parameter.p0"));
        Assert.Null(activity.GetTagItem("exception.message"));
        Assert.Null(activity.GetTagItem("exception.stacktrace"));
        Assert.Equal("/api/auth/sign-in", activity.GetTagItem("http.route"));
    }

    private sealed class DelegatingSink(Action<LogEvent> onEmit) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => onEmit(logEvent);
    }
}
