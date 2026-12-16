namespace Sankrav.Garage.Infrastructure.RateLimiting;

public sealed class RateLimitBucketRecord
{
    public string PolicyId { get; set; } = string.Empty;
    public string BucketKey { get; set; } = string.Empty;
    public DateTimeOffset WindowStart { get; set; }
    public int WindowSeconds { get; set; }
    public int Count { get; set; }
    public DateTimeOffset? BlockedUntil { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
