using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Sankrav.Garage.Application.Abstractions.Security;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed class SignOutTokens(IDataProtectionProvider provider) : ISignOutTokens
{
    private readonly IDataProtector _protector = provider.CreateProtector("Garage.SignOut.v1");

    public string Protect(Guid userId, Guid sessionId) => _protector.Protect($"{userId:N}/{sessionId:N}");

    public (Guid UserId, Guid SessionId)? Read(string token)
    {
        try
        {
            var parts = _protector.Unprotect(token).Split('/');
            return parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var user)
                && Guid.TryParseExact(parts[1], "N", out var session) ? (user, session) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
