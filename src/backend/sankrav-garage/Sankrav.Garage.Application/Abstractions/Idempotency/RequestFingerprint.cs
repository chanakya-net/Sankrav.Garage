using System.Security.Cryptography;
using System.Text.Json;

namespace Sankrav.Garage.Application.Abstractions.Idempotency;

/// <summary>
/// Request keys made on the phone let a retry return the stored result instead of repeating the work.
/// A key is stored with a hash of the request content, so the same key with different content is refused.
/// Shared by every feature that takes a request key (stage 2 opens jobs with it; later stages reuse it).
/// </summary>
public static class RequestFingerprint
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General);

    public static string Compute<T>(string scope, T content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new FingerprintEnvelope<T>(scope, content), Options);
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    private sealed record FingerprintEnvelope<T>(string Scope, T Content);
}

public static class RequestKeyScopes
{
    public const string OpenJob = "jobs.open";
    public const string CreateDocument = "documents.create";
    public const string CreateEstimate = "estimates.create";
    public const string CompleteJob = "jobs.complete";
    public const string CreateWorkshop = "workshops.create";
}
