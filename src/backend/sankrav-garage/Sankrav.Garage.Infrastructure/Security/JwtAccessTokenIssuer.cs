using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Sankrav.Garage.Application.Abstractions.Security;

namespace Sankrav.Garage.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required]
    public string Issuer { get; init; } = "sankrav-garage";

    [Required]
    public string Audience { get; init; } = "sankrav-garage-pwa";

    [Required]
    [MinLength(32)]
    public string SigningKey { get; init; } = string.Empty;

    [Range(1, 60)]
    public int AccessTokenMinutes { get; init; } = 15;

    [Range(1, 90)]
    public int RefreshTokenDays { get; init; } = 14;
}

public static class GarageClaimTypes
{
    public const string Subject = JwtRegisteredClaimNames.Sub;
    public const string SessionId = "sid";
    public const string SecurityVersion = "security_version";
    public const string DisplayName = "display_name";
    public const string Email = JwtRegisteredClaimNames.Email;
    public const string WorkshopId = "workshop_id";
    public const string WorkshopRole = "workshop_role";
    public const string MemberId = "member_id";
}

public sealed class JwtAccessTokenIssuer(IOptions<JwtOptions> options, ISignOutTokens signOutTokens) : IAccessTokenIssuer
{
    private readonly JwtOptions _options = options.Value;
    private readonly JwtSecurityTokenHandler _handler = new() { MapInboundClaims = false };

    public IssuedAccessToken Issue(AccessTokenInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var expiresAt = now.AddMinutes(_options.AccessTokenMinutes);
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>(8)
        {
            new(GarageClaimTypes.Subject, input.StaffUserId.ToString("D")),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(GarageClaimTypes.SessionId, input.SessionId.ToString("D")),
            new(GarageClaimTypes.SecurityVersion, input.SecurityVersion.ToString(CultureInfo.InvariantCulture)),
            new(GarageClaimTypes.DisplayName, input.DisplayName),
        };

        if (!string.IsNullOrWhiteSpace(input.Email))
        {
            claims.Add(new Claim(GarageClaimTypes.Email, input.Email));
        }

        if (input.WorkshopId.HasValue && input.WorkshopRole.HasValue)
        {
            claims.Add(new Claim(GarageClaimTypes.WorkshopId, input.WorkshopId.Value.ToString("D")));
            claims.Add(new Claim(GarageClaimTypes.WorkshopRole, input.WorkshopRole.Value.ToString()));
        }

        if (input.MemberId.HasValue)
        {
            claims.Add(new Claim(GarageClaimTypes.MemberId, input.MemberId.Value.ToString("D")));
        }

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return new IssuedAccessToken(_handler.WriteToken(token), expiresAt, signOutTokens.Protect(input.StaffUserId, input.SessionId));
    }
}
