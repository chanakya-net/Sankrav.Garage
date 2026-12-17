using System.Diagnostics;
using System.Text.RegularExpressions;
using OpenTelemetry;

namespace Sankrav.Garage.Infrastructure.Observability;

public sealed partial class SafeSpanProcessor : BaseProcessor<Activity>
{
    private static readonly string[] BlockedTags =
    [
        "db.statement",
        "db.query.text",
        "exception.message",
        "exception.stacktrace",
        "url.query",
    ];

    // Outgoing URLs can carry signed storage links (SAS), and /d/{token} paths carry share tokens.
    private static readonly string[] UrlTags = ["url.full", "http.url", "url.path", "http.target"];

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

        foreach (var tag in UrlTags)
        {
            if (data.GetTagItem(tag) is string url)
            {
                var scrubbed = url.IndexOf('?', StringComparison.Ordinal) is var q and >= 0 ? url[..q] : url;
                scrubbed = DocumentSharePathPattern().Replace(scrubbed, "$1" + LogEventRedactor.MaskedSentinel);
                if (!string.Equals(scrubbed, url, StringComparison.Ordinal))
                {
                    data.SetTag(tag, scrubbed);
                }
            }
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

    // /d/{token} share links and /a/{token} approval links.
    [GeneratedRegex(@"(?i)(/[da]/)[A-Za-z0-9\-_]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex DocumentSharePathPattern();
}
