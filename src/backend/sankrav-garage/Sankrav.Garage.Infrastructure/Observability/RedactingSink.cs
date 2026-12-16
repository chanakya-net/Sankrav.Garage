using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;

namespace Sankrav.Garage.Infrastructure.Observability;

public sealed class RedactingSink(ILogEventSink inner, LogEventRedactor redactor) : ILogEventSink, IDisposable
{
    private readonly ILogEventSink _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly LogEventRedactor _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));

    public void Emit(LogEvent logEvent) => _inner.Emit(_redactor.Redact(logEvent));

    public void Dispose()
    {
        if (_inner is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}

public static class RedactedSinkExtensions
{
    public static LoggerConfiguration Redacted(
        this LoggerSinkConfiguration sinkConfiguration,
        LogEventRedactor redactor,
        Action<LoggerSinkConfiguration> configure)
    {
        ArgumentNullException.ThrowIfNull(sinkConfiguration);
        ArgumentNullException.ThrowIfNull(redactor);
        ArgumentNullException.ThrowIfNull(configure);

        var wrapped = LoggerSinkConfiguration.Wrap(
            inner => new RedactingSink(inner, redactor),
            configure);

        return sinkConfiguration.Sink(wrapped);
    }
}
