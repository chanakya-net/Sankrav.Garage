using System.Diagnostics;
using OpenTelemetry;

namespace Sankrav.Garage.Infrastructure.Observability;

public sealed class SafeSpanProcessor : BaseProcessor<Activity>
{
    private static readonly string[] BlockedTags =
    [
        "db.statement",
        "db.query.text",
        "exception.message",
        "exception.stacktrace",
    ];

    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);

        if (data.Status == ActivityStatusCode.Error && !string.IsNullOrEmpty(data.StatusDescription))
        {
            data.SetStatus(ActivityStatusCode.Error, string.Empty);
        }

        foreach (var tag in BlockedTags)
        {
            data.SetTag(tag, null);
        }

        List<string>? parameterKeys = null;
        foreach (var tag in data.TagObjects)
        {
            if (tag.Key.StartsWith("db.query.parameter.", StringComparison.Ordinal))
            {
                parameterKeys ??= [];
                parameterKeys.Add(tag.Key);
            }
        }

        if (parameterKeys is null)
        {
            return;
        }

        foreach (var key in parameterKeys)
        {
            data.SetTag(key, null);
        }
    }
}
