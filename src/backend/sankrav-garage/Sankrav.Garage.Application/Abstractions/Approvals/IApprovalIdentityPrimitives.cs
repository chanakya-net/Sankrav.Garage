namespace Sankrav.Garage.Application.Abstractions.Approvals;

/// <summary>
/// Keyed hashing for the approval page's identity check. The job card number and the last 6 digits of the
/// customer's phone are hashed together with the request ID and a server-held key, so the stored value reveals
/// neither, and both are checked at once in constant time without saying which was wrong.
/// </summary>
public interface IApprovalIdentityPrimitives
{
    string HashIdentity(Guid requestId, string jobCardNumber, string phoneDigits);

    bool VerifyIdentity(Guid requestId, string storedHashHex, string jobCardNumber, string phoneDigits);

    /// <summary>The emailed approval page address &lt;c&gt;{PublicBaseUrl}/a/{token}&lt;/c&gt;. Never returned to staff.</summary>
    string BuildApprovalUrl(string rawToken);

    /// <summary>
    /// The scheme, host and port the emailed approval links point at (no trailing slash), so form posts from the
    /// page can be checked against the origin the customer's browser is really on.
    /// </summary>
    string PublicOrigin { get; }
}
