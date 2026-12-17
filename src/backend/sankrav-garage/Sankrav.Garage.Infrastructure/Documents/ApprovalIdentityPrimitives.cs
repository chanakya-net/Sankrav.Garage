using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Infrastructure.Notifications;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>
/// HMAC-SHA256 over the request ID, job card number and last phone digits, with the server-held document key.
/// A separate purpose prefix keeps these hashes apart from access-code hashes made with the same key.
/// </summary>
public sealed class ApprovalIdentityPrimitives : IApprovalIdentityPrimitives
{
    private readonly byte[] _key;
    private readonly string _publicBaseUrl;

    public ApprovalIdentityPrimitives(IOptions<DocumentOptions> documentOptions, IOptions<EmailOptions> emailOptions)
    {
        ArgumentNullException.ThrowIfNull(documentOptions);
        ArgumentNullException.ThrowIfNull(emailOptions);
        _key = DocumentAccessCodePrimitives.DecodeKey(documentOptions.Value.AccessCodeHmacKey);
        var baseUrl = string.IsNullOrWhiteSpace(documentOptions.Value.PublicBaseUrl)
            ? emailOptions.Value.PublicAppBaseUrl
            : documentOptions.Value.PublicBaseUrl;
        _publicBaseUrl = baseUrl.TrimEnd('/');
        PublicOrigin = Uri.TryCreate(_publicBaseUrl, UriKind.Absolute, out var parsed)
            ? parsed.GetLeftPart(UriPartial.Authority)
            : string.Empty;
    }

    public string PublicOrigin { get; }

    public string HashIdentity(Guid requestId, string jobCardNumber, string phoneDigits)
    {
        ArgumentNullException.ThrowIfNull(jobCardNumber);
        ArgumentNullException.ThrowIfNull(phoneDigits);
        return Convert.ToHexString(Compute(requestId, jobCardNumber, phoneDigits));
    }

    public bool VerifyIdentity(Guid requestId, string storedHashHex, string jobCardNumber, string phoneDigits)
    {
        if (string.IsNullOrWhiteSpace(storedHashHex) || string.IsNullOrEmpty(jobCardNumber) || string.IsNullOrEmpty(phoneDigits))
        {
            return false;
        }

        try
        {
            var expected = Convert.FromHexString(storedHashHex);
            var actual = Compute(requestId, jobCardNumber, phoneDigits);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public string BuildApprovalUrl(string rawToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawToken);
        return $"{_publicBaseUrl}/a/{Uri.EscapeDataString(rawToken)}";
    }

    private byte[] Compute(Guid requestId, string jobCardNumber, string phoneDigits)
    {
        // Length-prefixed so "12" + "3456" and "123" + "456" never make the same input.
        var payload = $"sankrav-garage:approval-identity:{requestId:D}:{jobCardNumber.Length}:{jobCardNumber}:{phoneDigits}";
        return HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload));
    }
}
