using System.Diagnostics;
using System.Text.RegularExpressions;
using FluentValidation;
using Sankrav.Garage.Infrastructure.Persistence;

namespace Sankrav.Garage.Api.Errors;

public interface ISafeErrorFactory
{
    PublicError Create(Exception exception, string traceId);
}

public sealed class SafeErrorFactory : ISafeErrorFactory
{
    public PublicError Create(Exception exception, string traceId)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(traceId);

        return exception switch
        {
            Infrastructure.Identity.AccountUnavailableException or Sankrav.Identity.Client.IdentityClientException => new PublicError(
                503, "Identity.Unavailable", "Sankrav Account is temporarily unavailable.", traceId),
            ValidationException validation => CreateValidationError(validation, traceId),
            BadHttpRequestException badRequest => new PublicError(
                badRequest.StatusCode,
                "Request.Invalid",
                "The request could not be read.",
                traceId),
            ArgumentException => new PublicError(
                StatusCodes.Status400BadRequest,
                "Request.Invalid",
                "One or more request parameters are invalid.",
                traceId),
            _ when PersistenceFailures.GetRowConflict(exception) is not null
                || PersistenceFailures.IsLockContention(exception) => new PublicError(
                StatusCodes.Status409Conflict,
                "Concurrency.Conflict",
                "The record was modified by another request. Refresh and try again.",
                traceId),
            UnauthorizedAccessException => new PublicError(
                StatusCodes.Status401Unauthorized,
                "Auth.Unauthorized",
                "Authentication is required.",
                traceId),
            _ => new PublicError(
                StatusCodes.Status500InternalServerError,
                "Internal.Unexpected",
                "An unexpected error occurred.",
                traceId),
        };
    }

    private static PublicError CreateValidationError(ValidationException validation, string traceId)
    {
        var fieldErrors = validation.Errors
            .Select(failure =>
            {
                var description = SanitizeValidationMessage(failure.ErrorMessage, failure.AttemptedValue);
                return new PublicFieldError(
                    string.IsNullOrWhiteSpace(failure.PropertyName) ? "Validation.Failed" : failure.PropertyName,
                    description);
            })
            .ToArray();

        return new PublicError(
            StatusCodes.Status400BadRequest,
            "Validation.Failed",
            "One or more validation errors occurred.",
            traceId,
            fieldErrors);
    }

    private static string SanitizeValidationMessage(string message, object? attemptedValue)
    {
        if (attemptedValue is string raw && raw.Length >= 4
            && message.Contains(raw, StringComparison.Ordinal))
        {
            return "The value is not valid.";
        }

        return message;
    }
}

public static partial class SafeTraceId
{
    public static string Resolve(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (Activity.Current is { TraceId: var activeTrace } && activeTrace != default)
        {
            return activeTrace.ToHexString();
        }

        if (!string.IsNullOrEmpty(context.TraceIdentifier) && ValidTracePattern().IsMatch(context.TraceIdentifier))
        {
            return context.TraceIdentifier;
        }

        var generated = ActivityTraceId.CreateRandom().ToHexString();
        context.TraceIdentifier = generated;
        return generated;
    }

    [GeneratedRegex("^[A-Za-z0-9:._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidTracePattern();
}
