namespace Sankrav.Garage.Application.Abstractions.Documents;

public sealed record GeneratedAccessCode(string FormattedCode, string HmacHashHex)
{
    public override string ToString() => nameof(GeneratedAccessCode);
}

public interface IDocumentAccessCodePrimitives
{
    /// <summary>Creates an 8-character code from the unambiguous 31-character alphabet, formatted <c>XXXX-XXXX</c>.</summary>
    GeneratedAccessCode CreateAccessCode(Guid linkId);

    /// <summary>Computes the keyed HMAC-SHA256 hash of a user-entered access code for <paramref name="linkId"/>.</summary>
    string HashAccessCode(Guid linkId, string rawCode);

    /// <summary>Constant-time comparison between a stored HMAC hex string and a candidate code.</summary>
    bool VerifyAccessCode(Guid linkId, string storedHashHex, string candidateCode);

    /// <summary>Builds the permanent public share URL <c>{PublicBaseUrl}/d/{token}</c>.</summary>
    string BuildPublicLinkUrl(string rawToken);

    /// <summary>Delays between failed access-code email delivery attempts before marking permanent failure.</summary>
    IReadOnlyList<TimeSpan> EmailRetryDelays { get; }
}
