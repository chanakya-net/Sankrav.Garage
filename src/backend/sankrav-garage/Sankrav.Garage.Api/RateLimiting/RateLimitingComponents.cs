using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Infrastructure.Hosting;

namespace Sankrav.Garage.Api.RateLimiting;

public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimiting";

    public string BucketKey { get; init; } = string.Empty;
    public string PreviousBucketKey { get; init; } = string.Empty;
    public bool FailClosed { get; init; } = true;
    public bool Enabled { get; init; } = true;
}

public sealed class RateLimitKeyHasher(IOptions<RateLimitOptions> options)
{
    private readonly byte[]? _currentKey = TryDecodeKey(options.Value.BucketKey);
    private readonly byte[]? _previousKey = TryDecodeKey(options.Value.PreviousBucketKey);

    public IReadOnlyList<string> HashKeys(string rawIdentifier)
    {
        ArgumentNullException.ThrowIfNull(rawIdentifier);
        var payload = Encoding.UTF8.GetBytes($"sankrav-garage:rl:{rawIdentifier}");
        if (_currentKey is null)
        {
            return [Convert.ToHexString(SHA256.HashData(payload))];
        }

        var current = Convert.ToHexString(HMACSHA256.HashData(_currentKey, payload));
        if (_previousKey is null)
        {
            return [current];
        }

        var previous = Convert.ToHexString(HMACSHA256.HashData(_previousKey, payload));
        return string.Equals(current, previous, StringComparison.Ordinal) ? [current] : [current, previous];
    }

    public static string NormalizeIp(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Mask to /56 so rotating across /64 subnets within a customer allocation shares one bucket
            // without lumping unrelated mobile-carrier subscribers inside a shared /48.
            var bytes = address.GetAddressBytes();
            Array.Clear(bytes, 7, 9);
            return new IPAddress(bytes).ToString();
        }

        return address.ToString();
    }

    private static byte[]? TryDecodeKey(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            var decoded = Convert.FromBase64String(base64);
            return decoded.Length >= 32 ? decoded : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

public interface IRateLimitAccountSubject
{
    string? AccountKey { get; }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class GarageRateLimitAttribute(
    string policyId,
    int limit,
    int windowSeconds,
    int backoffSeconds = 0,
    int accountLimit = 0,
    int accountWindowSeconds = 0,
    int accountBackoffSeconds = 0,
    bool accountPerNetwork = false) : Attribute
{
    public string PolicyId { get; } = policyId;
    public int Limit { get; } = limit;
    public int WindowSeconds { get; } = windowSeconds;
    public int BackoffSeconds { get; } = backoffSeconds;
    public int AccountLimit { get; } = accountLimit;
    public int AccountWindowSeconds { get; } = accountWindowSeconds > 0 ? accountWindowSeconds : windowSeconds;
    public int AccountBackoffSeconds { get; } = accountBackoffSeconds > 0 ? accountBackoffSeconds : backoffSeconds;
    public bool AccountPerNetwork { get; } = accountPerNetwork;
}

public sealed class RateLimitActionFilter(
    IAtomicRateLimitStore store,
    RateLimitKeyHasher keyHasher,
    IOptions<RateLimitOptions> options,
    TimeProvider timeProvider) : IAsyncActionFilter, IOrderedFilter
{
    public int Order => -3000;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        if (!options.Value.Enabled)
        {
            await next();
            return;
        }

        var policy = context.ActionDescriptor.EndpointMetadata.OfType<GarageRateLimitAttribute>().LastOrDefault();
        if (policy is null)
        {
            await next();
            return;
        }

        var budgets = BuildBudgets(context, policy);
        RateLimitResult result;
        try
        {
            result = await store.AcquireAsync(budgets, timeProvider.GetUtcNow(), context.HttpContext.RequestAborted);
        }
        catch (RateLimitStoreUnavailableException)
        {
            if (options.Value.FailClosed)
            {
                context.HttpContext.Response.Headers.RetryAfter = "5";
                var traceId = SafeTraceId.Resolve(context.HttpContext);
                context.Result = new ObjectResult(new PublicError(
                    StatusCodes.Status503ServiceUnavailable,
                    "RateLimit.Unavailable",
                    "Service is temporarily unable to process this request. Try again shortly.",
                    traceId))
                {
                    StatusCode = StatusCodes.Status503ServiceUnavailable,
                    ContentTypes = { "application/problem+json" },
                };
                return;
            }

            await next();
            return;
        }

        context.HttpContext.Response.Headers["X-RateLimit-Limit"] = result.Limit.ToString(CultureInfo.InvariantCulture);
        context.HttpContext.Response.Headers["X-RateLimit-Remaining"] =
            result.Remaining.ToString(CultureInfo.InvariantCulture);

        if (!result.Allowed)
        {
            context.HttpContext.Response.Headers.RetryAfter =
                result.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            var traceId = SafeTraceId.Resolve(context.HttpContext);
            context.Result = new ObjectResult(new PublicError(
                StatusCodes.Status429TooManyRequests,
                "RateLimit.Exceeded",
                "Too many attempts. Wait before trying again.",
                traceId))
            {
                StatusCode = StatusCodes.Status429TooManyRequests,
                ContentTypes = { "application/problem+json" },
            };
            return;
        }

        await next();
    }

    private List<RateBudget> BuildBudgets(ActionExecutingContext context, GarageRateLimitAttribute policy)
    {
        var ip = RateLimitKeyHasher.NormalizeIp(context.HttpContext.Connection.RemoteIpAddress);
        var ipKeys = keyHasher.HashKeys($"ip:{ip}");
        var budgets = new List<RateBudget>(ipKeys.Count * 2);
        foreach (var key in ipKeys)
        {
            budgets.Add(new RateBudget(policy.PolicyId, key, policy.Limit, policy.WindowSeconds, policy.BackoffSeconds));
        }

        if (policy.AccountLimit > 0)
        {
            var accountKey = ResolveAccountKey(context);
            if (!string.IsNullOrWhiteSpace(accountKey))
            {
                var rawAccountIdentifier = policy.AccountPerNetwork
                    ? $"acct-net:{policy.PolicyId}:{accountKey}:{ip}"
                    : $"acct:{policy.PolicyId}:{accountKey}";
                var acctKeys = keyHasher.HashKeys(rawAccountIdentifier);
                foreach (var key in acctKeys)
                {
                    budgets.Add(new RateBudget(
                        $"{policy.PolicyId}.account",
                        key,
                        policy.AccountLimit,
                        policy.AccountWindowSeconds,
                        policy.AccountBackoffSeconds));
                }
            }
        }

        return budgets;
    }

    private static string? ResolveAccountKey(ActionExecutingContext context)
    {
        foreach (var value in context.ActionArguments.Values)
        {
            if (value is IRateLimitAccountSubject subject && !string.IsNullOrWhiteSpace(subject.AccountKey))
            {
                return subject.AccountKey.Trim().ToLowerInvariant();
            }
        }

        return null;
    }
}

public sealed partial class RateLimitCleanupWorker(
    IAtomicRateLimitStore store,
    TimeProvider timeProvider,
    ILogger<RateLimitCleanupWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicWork.RunAsync(
            Interval,
            runAtStart: false,
            ct => RunCleanupOnceAsync(ct),
            ex => LogCleanupFailed(logger, ex.GetType().Name),
            stoppingToken);

    internal async Task<int> RunCleanupOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var deleted = await store.DeleteExpiredAsync(timeProvider.GetUtcNow(), 500, cancellationToken);
            if (deleted > 0)
            {
                LogCleanupDeleted(logger, deleted);
            }

            return deleted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCleanupFailed(logger, ex.GetType().Name);
            return 0;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleaned up {DeletedCount} expired rate-limit buckets.")]
    private static partial void LogCleanupDeleted(ILogger logger, int deletedCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rate-limit bucket cleanup failed with {FailureType}.")]
    private static partial void LogCleanupFailed(ILogger logger, string failureType);
}
