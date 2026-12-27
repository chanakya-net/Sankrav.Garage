using MessageBridge.Contracts.V2;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Domain.Common;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

/// <summary>Garage's connection to Sankrav Messages. Off by default.</summary>
public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    // The publisher package reads these two secrets from environment variables, by name.
    public const string ConnectionVariable = "GARAGE_MESSAGING_AMQP_URI";
    public const string EncryptionKeyVariable = "GARAGE_MESSAGING_ENCRYPTION_KEY";

    public bool Enabled { get; init; }

    /// <summary>The Messages environment, such as metatest.</summary>
    public string EnvironmentPrefix { get; init; } = "";

    public string ApplicationId { get; init; } = "sankrav-garage";

    public string ApiBaseUrl { get; init; } = "";

    /// <summary>A private certificate authority to trust for ApiBaseUrl instead of the system's. Local use.</summary>
    public string CaCertificateFile { get; init; } = "";

    /// <summary>The template and status token. Read-only: it cannot send.</summary>
    public string StatusToken { get; init; } = "";

    /// <summary>
    /// The contact and file token, which registers consents. May stay empty only locally, where Messages checks none.
    /// </summary>
    public string ContactToken { get; init; } = "";

    /// <summary>
    /// The version of the consent wording Messages expects. Changing it there cancels every consent registered so far.
    /// </summary>
    public string ConsentNotice { get; init; } = "";

    /// <summary>
    /// Local testing only: every message goes to this Indian mobile number instead of the customer's. Startup fails
    /// when it is set anywhere else, and in Development when it is missing.
    /// </summary>
    public string TestRecipient { get; init; } = "";

    /// <summary>
    /// How long a message about a delay or a cancellation waits, so staff can correct a mistake first. Zero sends it at
    /// once, for local testing.
    /// </summary>
    public TimeSpan ChangeNoticeDelay { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The ID in this Messages environment, for each template that has another one there than Garage's own name.
    /// </summary>
    public IReadOnlyDictionary<string, string> TemplateNames { get; init; } = new Dictionary<string, string>();

    /// <summary>Read straight from configuration so the services can be chosen before the container is built.</summary>
    public static bool IsEnabledIn(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetSection(SectionName).GetValue<bool>(nameof(Enabled));
    }

    public override string ToString() => nameof(MessagingOptions);
}

/// <summary>Refuses an incomplete or unprotected connection at startup. Failures never repeat a value.</summary>
internal sealed class MessagingOptionsValidator(IHostEnvironment? environment = null) : IValidateOptions<MessagingOptions>
{
    public ValidateOptionsResult Validate(string? name, MessagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var isLocal = environment is not null && (environment.IsDevelopment() || environment.IsEnvironment("Testing"));
        var failures = Failures(options, isLocal, Environment.GetEnvironmentVariable).ToList();
        if (environment is not null && environment.IsDevelopment() && options.TestRecipient.Length == 0)
        {
            failures.Add("Messaging:TestRecipient is required in Development, so no test message reaches a customer.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsNotToken(char c) => char.IsWhiteSpace(c) || char.IsControl(c);

    internal static IEnumerable<string> Failures(MessagingOptions options, bool isLocal, Func<string, string?> read)
    {
        if (string.IsNullOrWhiteSpace(options.EnvironmentPrefix) || string.IsNullOrWhiteSpace(options.ApplicationId)
            || string.IsNullOrWhiteSpace(options.StatusToken))
        {
            yield return "Messaging needs EnvironmentPrefix, ApplicationId and StatusToken when it is enabled.";
        }

        if (string.IsNullOrWhiteSpace(options.ContactToken) ? !isLocal : !UtilityWire.ValidId(options.ConsentNotice))
        {
            yield return "Messaging needs ContactToken and a valid ConsentNotice to register customer consents.";
        }

        // A line break left in a secret file would otherwise fail every request.
        if (options.StatusToken.Any(IsNotToken) || options.ContactToken.Any(IsNotToken))
        {
            yield return "Messaging:StatusToken and Messaging:ContactToken must not contain spaces or line breaks.";
        }

        if (!Uri.TryCreate(options.ApiBaseUrl, UriKind.Absolute, out var api) || api.Scheme != Uri.UriSchemeHttps
            || api.PathAndQuery != "/")
        {
            yield return "Messaging:ApiBaseUrl must be an https:// address without a path.";
        }

        if (options.TestRecipient.Length > 0 && (!isLocal || ContactNormalization.IndianMobile(options.TestRecipient) is null))
        {
            yield return "Messaging:TestRecipient is for local testing only and must be an Indian mobile number.";
        }

        if (options.ChangeNoticeDelay < TimeSpan.Zero || options.ChangeNoticeDelay > TimeSpan.FromHours(1))
        {
            yield return "Messaging:ChangeNoticeDelay must be between zero and one hour.";
        }

        if (!new MessageTemplateNames(options.TemplateNames).AreValid)
        {
            yield return "Messaging:TemplateNames needs a valid ID, a different one each, and only for: "
                + string.Join(", ", MessageTemplateNames.All) + ".";
        }

        if (options.CaCertificateFile.Length > 0 && !File.Exists(options.CaCertificateFile))
        {
            yield return "Messaging:CaCertificateFile does not exist.";
        }

        foreach (var failure in SecretFailures(isLocal, read))
        {
            yield return failure;
        }
    }

    private static IEnumerable<string> SecretFailures(bool isLocal, Func<string, string?> read)
    {
        // Unencrypted AMQP is only for the local Docker network.
        if (!Uri.TryCreate(read(MessagingOptions.ConnectionVariable), UriKind.Absolute, out var broker)
            || broker.UserInfo.Length == 0 || !(broker.Scheme == "amqps" || isLocal && broker.Scheme == "amqp"))
        {
            yield return MessagingOptions.ConnectionVariable + " must be an amqps:// address with credentials.";
        }

        var key = new byte[33];
        if (!Convert.TryFromBase64String(read(MessagingOptions.EncryptionKeyVariable) ?? "", key, out var length) || length != 32)
        {
            yield return MessagingOptions.EncryptionKeyVariable + " must be 32 bytes in base64.";
        }
    }
}
