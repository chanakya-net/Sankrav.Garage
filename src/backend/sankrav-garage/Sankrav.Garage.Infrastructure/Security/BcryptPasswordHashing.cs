using Sankrav.Garage.Application.Abstractions.Security;

namespace Sankrav.Garage.Infrastructure.Security;

public sealed class BcryptPasswordHashing(int workFactor = 12) : IPasswordHashing
{
    private readonly int _workFactor = workFactor;

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        return BCrypt.Net.BCrypt.HashPassword(password, BCrypt.Net.BCrypt.GenerateSalt(_workFactor));
    }

    public bool Verify(string password, string hash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(hash))
        {
            return false;
        }

        try
        {
            return BCrypt.Net.BCrypt.Verify(password, hash);
        }
        catch (BCrypt.Net.SaltParseException)
        {
            return false;
        }
    }
}
