namespace Sankrav.Garage.Application.Abstractions.RateLimiting;

public sealed record RateBudget(
    string PolicyId,
    string BucketKey,
    int Limit,
    int WindowSeconds,
    int BackoffSeconds = 0);

public sealed record RateLimitResult(
    bool Allowed,
    int Limit,
    int Remaining,
    int RetryAfterSeconds);

public sealed class RateLimitStoreUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public interface IAtomicRateLimitStore
{
    Task<RateLimitResult> AcquireAsync(
        IReadOnlyList<RateBudget> budgets,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<int> DeleteExpiredAsync(
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken);
}
