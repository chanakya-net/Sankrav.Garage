using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Sankrav.Garage.Infrastructure.Observability;

public sealed partial record SafeExceptionDescription(
    IReadOnlyList<string> ExceptionTypes,
    IReadOnlyList<string> ExceptionFrames,
    string? SqlState,
    int? ProviderStatus)
{
    private const int MaxExceptionDepth = 8;
    private const int MaxStackFrames = 48;

    private static readonly Regex SqlStatePattern = CreateSqlStatePattern();
    private static readonly Regex AsyncMethodPattern = CreateAsyncMethodPattern();

    public static SafeExceptionDescription Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var types = new List<string>(4);
        string? sqlState = null;
        int? providerStatus = null;
        var current = exception;

        while (current is not null && types.Count < MaxExceptionDepth)
        {
            types.Add(current.GetType().FullName ?? current.GetType().Name);
            sqlState ??= ExtractSqlState(current);
            providerStatus ??= ExtractProviderStatus(current);
            current = current.InnerException;
        }

        return new SafeExceptionDescription(types, ExtractFrames(exception), sqlState, providerStatus);
    }

    private static string? ExtractSqlState(Exception exception) =>
        exception is DbException { SqlState: { } state } && SqlStatePattern.IsMatch(state) ? state : null;

    private static int? ExtractProviderStatus(Exception exception) =>
        exception is HttpRequestException { StatusCode: { } code } ? (int)code : null;

    private static List<string> ExtractFrames(Exception exception)
    {
        var trace = new StackTrace(exception, fNeedFileInfo: false);
        var frames = trace.GetFrames();
        var result = new List<string>(Math.Min(frames.Length, MaxStackFrames));

        foreach (var frame in frames)
        {
            if (result.Count >= MaxStackFrames)
            {
                break;
            }

            var formatted = FormatFrame(frame);
            if (formatted is not null)
            {
                result.Add(formatted);
            }
        }

        return result;
    }

    private static string? FormatFrame(StackFrame frame)
    {
        var method = frame.GetMethod();
        var declaring = method?.DeclaringType;
        if (method is null || declaring is null)
        {
            return null;
        }

        var asyncMatch = AsyncMethodPattern.Match(declaring.Name);
        if (asyncMatch.Success && declaring.DeclaringType is { } owner)
        {
            return $"{owner.FullName ?? owner.Name}.{asyncMatch.Groups[1].Value}";
        }

        return $"{declaring.FullName ?? declaring.Name}.{method.Name}";
    }

    [GeneratedRegex("^[0-9A-Z]{5}$", RegexOptions.CultureInvariant)]
    private static partial Regex CreateSqlStatePattern();

    [GeneratedRegex("^<([^>]+)>d__\\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex CreateAsyncMethodPattern();
}
