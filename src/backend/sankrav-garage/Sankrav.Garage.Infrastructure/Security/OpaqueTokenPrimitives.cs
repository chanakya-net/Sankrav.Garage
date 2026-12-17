using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Security;

public sealed class OpaqueTokenPrimitives : IOpaqueTokenPrimitives
{
    public const int SecretBytes = 64;

    public OpaqueToken CreateToken() => CreateToken(SecretBytes);

    public OpaqueToken CreateToken(int secretBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(secretBytes, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(secretBytes, 128);
        Span<byte> randomBytes = stackalloc byte[secretBytes];
        RandomNumberGenerator.Fill(randomBytes);
        var plaintext = Base64Url.EncodeToString(randomBytes);
        return new OpaqueToken(plaintext, HashToken(plaintext));
    }

    public string HashToken(string plaintext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, hash);
        return Convert.ToHexString(hash);
    }

    public string CreateNumericCode(int digits = 6)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(digits, 4);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(digits, 9);

        var upperBound = (int)Math.Pow(10, digits);
        var value = RandomNumberGenerator.GetInt32(0, upperBound);
        return value.ToString($"D{digits}", CultureInfo.InvariantCulture);
    }

    public string HashVerificationCode(Guid staffUserId, VerificationPurpose purpose, string code)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        var payload = $"{staffUserId:N}:{(int)purpose}:{code.Trim()}";
        return HashToken(payload);
    }

    public bool FixedTimeEqualsHex(string expectedHex, string actualHex)
    {
        if (string.IsNullOrEmpty(expectedHex) || string.IsNullOrEmpty(actualHex) || expectedHex.Length != actualHex.Length)
        {
            return false;
        }

        try
        {
            var expectedBytes = Convert.FromHexString(expectedHex);
            var actualBytes = Convert.FromHexString(actualHex);
            return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
