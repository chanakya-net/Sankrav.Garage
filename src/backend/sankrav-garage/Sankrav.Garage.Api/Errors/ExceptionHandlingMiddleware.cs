using System.Text.Json;
using System.Text.RegularExpressions;
using Sankrav.Garage.Infrastructure.Observability;

namespace Sankrav.Garage.Api.Errors;

public sealed record SafeDiagnosticContext(
    string TraceId,
    string ErrorCode,
    int StatusCode,
    string Method,
    string RouteTemplate,
    bool ResponseStarted);

public interface ISafeDiagnosticWriter
{
    void Unexpected(SafeDiagnosticContext context, Exception exception);
    void Rejected(SafeDiagnosticContext context, Exception exception);
}

public sealed partial class SafeDiagnosticWriter(ILogger<SafeDiagnosticWriter> logger) : ISafeDiagnosticWriter
{
    public void Unexpected(SafeDiagnosticContext context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(exception);

        var safe = SafeExceptionDescription.Describe(exception);
        var endpoint = $"{context.Method} {context.RouteTemplate}";
        var outcome = $"Status={context.StatusCode} Code={context.ErrorCode} Started={context.ResponseStarted}";
        var provider = safe.ProviderStatus?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";
        var detail = $"SqlState={safe.SqlState ?? "none"} ProviderStatus={provider}";
        LogUnexpected(
            logger,
            context.TraceId,
            endpoint,
            outcome,
            string.Join(" -> ", safe.ExceptionTypes),
            detail);
    }

    public void Rejected(SafeDiagnosticContext context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(exception);

        var safe = SafeExceptionDescription.Describe(exception);
        var endpoint = $"{context.Method} {context.RouteTemplate}";
        var outcome = $"Status={context.StatusCode} Code={context.ErrorCode}";
        LogRejected(
            logger,
            context.TraceId,
            endpoint,
            outcome,
            string.Join(" -> ", safe.ExceptionTypes));
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Request failed TraceId={TraceId} Endpoint={Endpoint} {Outcome} Types={Types} {Detail}")]
    private static partial void LogUnexpected(
        ILogger logger,
        string traceId,
        string endpoint,
        string outcome,
        string types,
        string detail);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Request rejected TraceId={TraceId} Endpoint={Endpoint} {Outcome} Types={Types}")]
    private static partial void LogRejected(
        ILogger logger,
        string traceId,
        string endpoint,
        string outcome,
        string types);
}

public sealed partial class ExceptionHandlingMiddleware(
    RequestDelegate next,
    ISafeErrorFactory errorFactory,
    ISafeDiagnosticWriter diagnostics)
{
    private static readonly JsonSerializerOptions ProblemJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            await next(context);
        }
        catch (Exception ex) when (IsCallerDisconnect(context, ex))
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 499;
            }
        }
#pragma warning disable CA1031 // Top-level middleware converts every unhandled exception into a safe problem response.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            var traceId = SafeTraceId.Resolve(context);
            var publicError = errorFactory.Create(ex, traceId);
            var diagContext = BuildContext(context, traceId, publicError);

            if (publicError.Status >= StatusCodes.Status500InternalServerError)
            {
                diagnostics.Unexpected(diagContext, ex);
            }
            else
            {
                diagnostics.Rejected(diagContext, ex);
            }

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            context.Response.Clear();
            context.Response.StatusCode = publicError.Status;
            context.Response.ContentType = "application/problem+json";
            await JsonSerializer.SerializeAsync(context.Response.Body, publicError, ProblemJsonOptions);
        }
    }

    private static bool IsCallerDisconnect(HttpContext context, Exception exception) =>
        context.RequestAborted.IsCancellationRequested && exception is OperationCanceledException or IOException;

    private static SafeDiagnosticContext BuildContext(HttpContext context, string traceId, PublicError error)
    {
        var method = SafeMethodPattern().IsMatch(context.Request.Method) ? context.Request.Method : "UNKNOWN";
        var route = context.GetEndpoint() is RouteEndpoint endpoint && !string.IsNullOrEmpty(endpoint.RoutePattern.RawText)
            ? endpoint.RoutePattern.RawText
            : "unmatched";

        return new SafeDiagnosticContext(
            traceId,
            error.Code,
            error.Status,
            method,
            route,
            context.Response.HasStarted);
    }

    [GeneratedRegex("^[A-Z]{1,16}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeMethodPattern();
}
