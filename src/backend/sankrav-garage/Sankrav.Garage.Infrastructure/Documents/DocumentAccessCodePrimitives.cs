using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Infrastructure.Notifications;

namespace Sankrav.Garage.Infrastructure.Documents;

public sealed class DocumentOptions
{
    public const string SectionName = "Documents";

    /// <summary>
    /// Server-held secret key for access-code HMAC-SHA256 hashes (base64 or raw string, at least 32 bytes).
    /// Never stored in the database.
    /// </summary>
    [Required]
    [MinLength(32)]
    public string AccessCodeHmacKey { get; init; } = string.Empty;

    /// <summary>Optional override for public share link origin; defaults to <c>Email:PublicAppBaseUrl</c>.</summary>
    public string PublicBaseUrl { get; init; } = string.Empty;

    /// <summary>
    /// Backoff delays (in seconds) between failed access-code email retries.
    /// Defaults to 5 s, 30 s, 2 min, 10 min (5 total attempts across ~12.5 minutes).
    /// </summary>
    public IReadOnlyList<int> EmailRetryDelaysSeconds { get; init; } = [5, 30, 120, 600];
}

public sealed class DocumentAccessCodePrimitives : IDocumentAccessCodePrimitives
{
    // 31 unambiguous characters: digits 2-9 (no 0 or 1) and letters A-Z without I, L or O.
    public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    public const int CodeLength = 8;
    public const int ShortCodeLength = 6;

    private readonly byte[] _hmacKey;
    private readonly string _publicBaseUrl;

    public DocumentAccessCodePrimitives(IOptions<DocumentOptions> documentOptions, IOptions<EmailOptions> emailOptions)
    {
        ArgumentNullException.ThrowIfNull(documentOptions);
        ArgumentNullException.ThrowIfNull(emailOptions);

        _hmacKey = DecodeKey(documentOptions.Value.AccessCodeHmacKey);
        var baseUrl = string.IsNullOrWhiteSpace(documentOptions.Value.PublicBaseUrl)
            ? emailOptions.Value.PublicAppBaseUrl
            : documentOptions.Value.PublicBaseUrl;
        _publicBaseUrl = baseUrl.TrimEnd('/');
        EmailRetryDelays = (documentOptions.Value.EmailRetryDelaysSeconds ?? [])
            .Select(seconds => TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 3600)))
            .ToArray();
    }

    public IReadOnlyList<TimeSpan> EmailRetryDelays { get; }

    public DocumentAccessCodes CreateAccessCodes(Guid linkId) => new(CreateLongCode(linkId), CreateShortCode(linkId));

    private GeneratedAccessCode CreateShortCode(Guid linkId)
    {
        // Never a leading zero: Meta checks the value, and does not say whether it reads it as a number.
        var code = RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString(CultureInfo.InvariantCulture);
        return new GeneratedAccessCode(code, ComputeHmacHex(linkId, code));
    }

    private GeneratedAccessCode CreateLongCode(Guid linkId)
    {
        Span<char> raw = stackalloc char[CodeLength];
        for (var i = 0; i < CodeLength; i++)
        {
            raw[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        var formatted = $"{new string(raw[..4])}-{new string(raw[4..])}";
        var hash = ComputeHmacHex(linkId, raw);
        return new GeneratedAccessCode(formatted, hash);
    }

    public string HashAccessCode(Guid linkId, string rawCode)
    {
        var canonical = NormalizeCode(rawCode);
        return ComputeHmacHex(linkId, canonical.AsSpan());
    }

    public bool VerifyAccessCode(Guid linkId, string storedHashHex, string candidateCode)
    {
        if (string.IsNullOrWhiteSpace(storedHashHex) || string.IsNullOrWhiteSpace(candidateCode))
        {
            return false;
        }

        var canonical = NormalizeCode(candidateCode);
        if (canonical.Length is not (CodeLength or ShortCodeLength))
        {
            return false;
        }

        try
        {
            var expectedBytes = Convert.FromHexString(storedHashHex);
            var actualBytes = ComputeHmacBytes(linkId, canonical.AsSpan());
            return expectedBytes.Length == actualBytes.Length
                && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public string BuildPublicLinkUrl(string rawToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawToken);
        return $"{_publicBaseUrl}/d/{Uri.EscapeDataString(rawToken)}";
    }

    public static string NormalizeCode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        Span<char> buffer = stackalloc char[Math.Min(input.Length, 32)];
        var count = 0;
        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch) || ch == '-')
            {
                continue;
            }

            if (count >= buffer.Length)
            {
                return string.Empty;
            }

            buffer[count++] = char.ToUpperInvariant(ch);
        }

        return new string(buffer[..count]);
    }

    private string ComputeHmacHex(Guid linkId, ReadOnlySpan<char> canonicalCode) =>
        Convert.ToHexString(ComputeHmacBytes(linkId, canonicalCode));

    private byte[] ComputeHmacBytes(Guid linkId, ReadOnlySpan<char> canonicalCode)
    {
        var payload = $"sankrav-garage:doc-code:{linkId:D}:{canonicalCode}";
        return HMACSHA256.HashData(_hmacKey, Encoding.UTF8.GetBytes(payload));
    }

    internal static byte[] DecodeKey(string configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException("Documents:AccessCodeHmacKey must be configured.");
        }

        var trimmed = configured.Trim();
        try
        {
            var decoded = Convert.FromBase64String(trimmed);
            if (decoded.Length >= 32)
            {
                return decoded;
            }
        }
        catch (FormatException)
        {
            // Accept high-entropy UTF-8 strings >= 32 bytes as well.
        }

        var utf8 = Encoding.UTF8.GetBytes(trimmed);
        if (utf8.Length < 32)
        {
            throw new InvalidOperationException("Documents:AccessCodeHmacKey must be at least 32 bytes.");
        }

        return utf8;
    }
}
