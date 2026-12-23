using System.Text.RegularExpressions;
using Serilog.Events;
using Serilog.Parsing;

namespace Sankrav.Garage.Infrastructure.Observability;

public sealed partial class LogEventRedactor(bool maskPersonalData = true)
{
    public const string MaskedSentinel = "***MASKED***";
    public const string TruncatedSentinel = "***TRUNCATED***";

    private const int MaxDepth = 8;
    private const int MaxElements = 100;
    private const int MaxStringLength = 4096;

    private static readonly string[] CredentialSuffixes =
    [
        "querystring", "authorization", "cookie", "code", "otp", "token", "password", "passwd",
        "attempt", "handoff", "verifier", "tabdigest", "state", "nonce", "csrf", "returnurl", "navigationurl",
        "secret", "apikey", "privatekey", "connectionstring", "refresh", "link",

        // Push:Firebase:ServiceAccountJson holds a whole service-account key (with its private_key).
        "serviceaccountjson",

        // The Sankrav Messages connection.
        "amqpuri", "encryptionkey",

        // The two identity-check answers on the approval page.
        "phonedigits", "jobnumber",
    ];

    private static readonly string[] PersonalDataSuffixes =
    [
        "email", "phone", "mobile", "address", "cardnumber", "aadhaar", "pan",

        // Free text a customer or staff member wrote: Comment, CustomerComment, Note, CustomerNote, EvidenceNote.
        "comment", "note",
    ];

    private readonly bool _maskPersonalData = maskPersonalData;

    public LogEvent Redact(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        var properties = new List<LogEventProperty>(logEvent.Properties.Count + 4);
        foreach (var pair in logEvent.Properties)
        {
            properties.Add(new LogEventProperty(pair.Key, RedactProperty(pair.Key, pair.Value, 0)));
        }

        if (logEvent.Exception is { } ex)
        {
            var safe = SafeExceptionDescription.Describe(ex);
            properties.Add(new LogEventProperty("ExceptionTypes", ToSequence(safe.ExceptionTypes)));
            properties.Add(new LogEventProperty("ExceptionFrames", ToSequence(safe.ExceptionFrames)));
            if (safe.SqlState is not null)
            {
                properties.Add(new LogEventProperty("SqlState", new ScalarValue(safe.SqlState)));
            }

            if (safe.ProviderStatus.HasValue)
            {
                properties.Add(new LogEventProperty("ProviderStatus", new ScalarValue(safe.ProviderStatus.Value)));
            }
        }

        var safeTemplate = RedactTemplate(logEvent.MessageTemplate);
        return new LogEvent(
            logEvent.Timestamp,
            logEvent.Level,
            exception: null,
            safeTemplate,
            properties,
            logEvent.TraceId ?? default,
            logEvent.SpanId ?? default);
    }

    public string ScrubText(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var result = input.Length > MaxStringLength ? string.Concat(input.AsSpan(0, MaxStringLength), TruncatedSentinel) : input;
        result = CallbackQueryPattern().Replace(result, "$1" + MaskedSentinel);
        result = BearerPattern().Replace(result, "$1" + MaskedSentinel);
        result = IdentityFragmentPattern().Replace(result, "$1" + MaskedSentinel);
        result = IdentityCredentialPattern().Replace(result, "$1" + MaskedSentinel);
        result = QuerySecretPattern().Replace(result, "$1" + MaskedSentinel);
        result = KeyValueSecretPattern().Replace(result, "$1" + MaskedSentinel);
        result = DocumentSharePathPattern().Replace(result, "$1" + MaskedSentinel);
        result = BrokerCredentialPattern().Replace(result, "$1" + MaskedSentinel + "@");
        result = PrivateKeyBlockPattern().Replace(result, MaskedSentinel);

        if (_maskPersonalData)
        {
            result = EmailPattern().Replace(result, MaskedSentinel);
        }

        return result;
    }

    private LogEventPropertyValue RedactProperty(string name, LogEventPropertyValue value, int depth)
    {
        if (IsSensitiveName(name))
        {
            return new ScalarValue(MaskedSentinel);
        }

        return RedactValue(value, depth);
    }

    private LogEventPropertyValue RedactValue(LogEventPropertyValue value, int depth)
    {
        if (depth >= MaxDepth)
        {
            return new ScalarValue(TruncatedSentinel);
        }

        return value switch
        {
            ScalarValue scalar => RedactScalar(scalar),
            SequenceValue seq => RedactSequence(seq, depth + 1),
            StructureValue structure => RedactStructure(structure, depth + 1),
            DictionaryValue dict => RedactDictionary(dict, depth + 1),
            _ => new ScalarValue(MaskedSentinel),
        };
    }

    private ScalarValue RedactScalar(ScalarValue scalar) =>
        scalar.Value switch
        {
            null => scalar,
            Exception => new ScalarValue(MaskedSentinel),
            string text => new ScalarValue(ScrubText(text)),
            Uri uri => new ScalarValue(ScrubText(uri.ToString())),
            bool or byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal or Guid or DateTime or DateTimeOffset or TimeSpan => scalar,
            _ => new ScalarValue(ScrubText(scalar.Value.ToString() ?? string.Empty)),
        };

    private SequenceValue RedactSequence(SequenceValue sequence, int depth)
    {
        var items = new List<LogEventPropertyValue>(Math.Min(sequence.Elements.Count, MaxElements));
        foreach (var element in sequence.Elements.Take(MaxElements))
        {
            items.Add(RedactValue(element, depth));
        }

        return new SequenceValue(items);
    }

    private LogEventPropertyValue RedactStructure(StructureValue structure, int depth)
    {
        if (structure.TypeTag is not null && structure.TypeTag.EndsWith("Exception", StringComparison.Ordinal))
        {
            return new ScalarValue(MaskedSentinel);
        }

        var props = new List<LogEventProperty>(Math.Min(structure.Properties.Count, MaxElements));
        foreach (var prop in structure.Properties.Take(MaxElements))
        {
            props.Add(new LogEventProperty(prop.Name, RedactProperty(prop.Name, prop.Value, depth)));
        }

        return new StructureValue(props, structure.TypeTag);
    }

    private DictionaryValue RedactDictionary(DictionaryValue dictionary, int depth)
    {
        var entries = dictionary.Elements
            .Take(MaxElements)
            .Select(pair =>
            {
                var keyText = pair.Key.Value?.ToString() ?? string.Empty;
                var redactedKey = RedactScalar(pair.Key);
                var redactedValue = IsSensitiveName(keyText)
                    ? new ScalarValue(MaskedSentinel)
                    : RedactValue(pair.Value, depth);
                return new KeyValuePair<ScalarValue, LogEventPropertyValue>(redactedKey, redactedValue);
            })
            .DistinctBy(pair => pair.Key);

        return new DictionaryValue(entries);
    }

    private MessageTemplate RedactTemplate(MessageTemplate template)
    {
        var scrubbed = ScrubText(template.Text);
        if (string.Equals(scrubbed, template.Text, StringComparison.Ordinal))
        {
            return template;
        }

        return new MessageTemplateParser().Parse(scrubbed);
    }

    private bool IsSensitiveName(string name)
    {
        var normalized = NormalizeName(name);
        if (MatchesAnySuffix(normalized, CredentialSuffixes))
        {
            return true;
        }

        return _maskPersonalData && MatchesAnySuffix(normalized, PersonalDataSuffixes);
    }

    private static string NormalizeName(string name)
    {
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 128)];
        var count = 0;
        foreach (var ch in name)
        {
            if (count >= buffer.Length)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(ch))
            {
                buffer[count++] = char.ToLowerInvariant(ch);
            }
        }

        return new string(buffer[..count]);
    }

    private static bool MatchesAnySuffix(string normalized, string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static SequenceValue ToSequence(IReadOnlyList<string> values) =>
        new(values.Select(v => new ScalarValue(v)));

    [GeneratedRegex(@"(?i)\b((?:Bearer|Basic)\s+)[A-Za-z0-9\-._~+/=]{12,}", RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    // sig, skoid and sktid are the signature and signing identity of Azure SAS links (photo viewing links).
    [GeneratedRegex(
        @"(?i)([?&](?:token|code|error(?:_uri|_description)?|state|attempt|handoff|" +
        @"otp|secret|password|apikey|refresh|sig|skoid|sktid)=)[^&\s]+",
        RegexOptions.CultureInvariant)]
    private static partial Regex QuerySecretPattern();

    [GeneratedRegex(@"(?i)(/api/identity/callback/?\?)[^\s""']+", RegexOptions.CultureInvariant)]
    private static partial Regex CallbackQueryPattern();

    [GeneratedRegex(@"(?i)(/(?:join|app-return/[a-z]+)#)[^\s""']+", RegexOptions.CultureInvariant)]
    private static partial Regex IdentityFragmentPattern();

    [GeneratedRegex(
        @"(?i)(\b(?:attempt|handoff|verifier|tab_?secret|tab_?digest|return_?code|state|nonce|csrf|sign_?out_?token)" +
        @"[""']?\s*[:=]\s*[""']?)[^\s,;&""']+", RegexOptions.CultureInvariant)]
    private static partial Regex IdentityCredentialPattern();

    [GeneratedRegex(
        @"(?i)(\b(?:password|passwd|secret|token|refresh_?token|access_?token|code|otp|api_?key|authorization)\s*[:=]\s*)[^\s,;""']+",
        RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretPattern();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    // A PEM private key anywhere in text (a service-account key JSON keeps it as one string with escaped newlines).
    [GeneratedRegex(
        @"-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)",
        RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex PrivateKeyBlockPattern();

    [GeneratedRegex(@"(?i)(\bamqps?://)[^@/\s]+@", RegexOptions.CultureInvariant)]
    private static partial Regex BrokerCredentialPattern();

    // /d/{token} share links and /a/{token} approval links.
    [GeneratedRegex(@"(?i)(/[da]/)[A-Za-z0-9\-_]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex DocumentSharePathPattern();
}
