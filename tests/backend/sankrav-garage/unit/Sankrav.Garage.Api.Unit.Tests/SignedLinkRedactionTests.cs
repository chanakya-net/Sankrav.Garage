using System.Diagnostics;
using Sankrav.Garage.Infrastructure.Observability;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class SignedLinkRedactionTests
{
    private const string SasLink =
        "https://garagephotos.blob.core.windows.net/garage-photos/w/j/p?sv=2025-01-05&se=2026-12-17T10%3A00%3A00Z" +
        "&sr=b&sp=r&skoid=11111111-2222&sktid=33333333-4444&sig=AbCdEf0123456789%2BxyzSECRET%3D";

    [Fact]
    public void LogRedactor_MasksTheSasSignatureAndSigningIdentity()
    {
        var scrubbed = new LogEventRedactor().ScrubText($"Viewing link {SasLink} issued");
        Assert.DoesNotContain("SECRET", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("11111111-2222", scrubbed, StringComparison.Ordinal);
        Assert.Contains("sig=" + LogEventRedactor.MaskedSentinel, scrubbed, StringComparison.Ordinal);
        Assert.Contains("/garage-photos/w/j/p", scrubbed, StringComparison.Ordinal);
    }

    [Fact]
    public void SpanProcessor_DropsQueryStringsFromUrlTags()
    {
        using var activity = new Activity("blob.read");
        activity.SetTag("url.full", SasLink);
        activity.SetTag("http.url", SasLink);
        activity.SetTag("url.query", "sig=SECRET");
        activity.SetTag("url.path", "/garage-photos/w/j/p");

        using var processor = new SafeSpanProcessor();
        processor.OnEnd(activity);

        Assert.Equal("https://garagephotos.blob.core.windows.net/garage-photos/w/j/p", activity.GetTagItem("url.full"));
        Assert.Equal("https://garagephotos.blob.core.windows.net/garage-photos/w/j/p", activity.GetTagItem("http.url"));
        Assert.Null(activity.GetTagItem("url.query"));
        Assert.Equal("/garage-photos/w/j/p", activity.GetTagItem("url.path"));
    }
}
