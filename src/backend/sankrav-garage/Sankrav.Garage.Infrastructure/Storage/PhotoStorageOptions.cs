using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Sankrav.Garage.Infrastructure.Storage;

public sealed class PhotoStorageOptions
{
    public const string SectionName = "PhotoStorage";
    public const string AzureBlobProvider = "AzureBlob";
    public const string DisabledProvider = "Disabled";
    public const string EmulatorAccountName = "devstoreaccount1";

    /// <summary><c>AzureBlob</c>, or <c>Disabled</c> (Development and Testing only).</summary>
    public string Provider { get; set; } = DisabledProvider;

    /// <summary>The account's blob endpoint in Azure (https). Reached with the managed identity.</summary>
    public string? BlobServiceUri { get; set; }

    public string? ManagedIdentityClientId { get; set; }

    /// <summary>
    /// Azurite only. Real storage accounts have shared keys switched off, so a connection string
    /// for any account other than the emulator's is refused.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>Azurite only: creates the private container on first use.</summary>
    public bool CreateContainerIfNotExists { get; set; }

    /// <summary>
    /// Azurite only: the emulator endpoint as the browser reaches it (for example
    /// http://localhost:10010/devstoreaccount1) when the API reaches it by another name.
    /// </summary>
    public string? EmulatorPublicBlobEndpoint { get; set; }

    /// <summary>
    /// Azurite outside Development and Testing. Only the local Docker stack sets this: it runs the API as
    /// Production. A deployed API must never store photos in an emulator.
    /// </summary>
    public bool AllowEmulator { get; set; }

    public string ContainerName { get; set; } = "garage-photos";

    /// <summary>How long a viewing link works, in minutes (1–15).</summary>
    public int ReadLinkMinutes { get; set; } = 5;

    public bool IsEnabled => string.Equals(Provider, AzureBlobProvider, StringComparison.Ordinal);

    public bool UsesEmulator => !string.IsNullOrWhiteSpace(ConnectionString);
}

internal sealed partial class PhotoStorageOptionsValidator(IHostEnvironment? environment = null)
    : IValidateOptions<PhotoStorageOptions>
{
    public ValidateOptionsResult Validate(string? name, PhotoStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        var isLocal = environment is not null
            && (environment.IsDevelopment() || environment.IsEnvironment("Testing"));

        var isAzure = options.IsEnabled;
        var isDisabled = string.Equals(options.Provider, PhotoStorageOptions.DisabledProvider, StringComparison.Ordinal);
        if (!isAzure && !isDisabled)
        {
            failures.Add("PhotoStorage:Provider must be 'AzureBlob' or 'Disabled'.");
        }

        if (isDisabled && !isLocal)
        {
            failures.Add("PhotoStorage:Provider may be 'Disabled' only in Development or Testing.");
        }

        if (isAzure)
        {
            ValidateTarget(options, failures);
        }

        if (options.UsesEmulator && !isLocal && !options.AllowEmulator)
        {
            failures.Add(
                "PhotoStorage:ConnectionString (Azurite) is accepted outside Development and Testing only with " +
                "PhotoStorage:AllowEmulator=true, which only the local Docker stack sets.");
        }

        ValidateEmulatorOnlySettings(options, failures);

        if (!ContainerNamePattern().IsMatch(options.ContainerName ?? string.Empty))
        {
            failures.Add("PhotoStorage:ContainerName must be a valid blob container name.");
        }

        if (options.ReadLinkMinutes is < 1 or > 15)
        {
            failures.Add("PhotoStorage:ReadLinkMinutes must be between 1 and 15.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateTarget(PhotoStorageOptions options, List<string> failures)
    {
        if (options.UsesEmulator)
        {
            if (!IsEmulatorConnectionString(options.ConnectionString!))
            {
                failures.Add(
                    "PhotoStorage:ConnectionString is accepted only for the Azurite emulator. " +
                    "Use BlobServiceUri and the managed identity for Azure.");
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(options.BlobServiceUri)
            || !Uri.TryCreate(options.BlobServiceUri, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("PhotoStorage:BlobServiceUri must be a valid https:// URI when Provider is AzureBlob.");
        }
    }

    private static void ValidateEmulatorOnlySettings(PhotoStorageOptions options, List<string> failures)
    {
        if (options.UsesEmulator)
        {
            if (!string.IsNullOrWhiteSpace(options.EmulatorPublicBlobEndpoint)
                && (!Uri.TryCreate(options.EmulatorPublicBlobEndpoint, UriKind.Absolute, out var endpoint)
                    || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)))
            {
                failures.Add("PhotoStorage:EmulatorPublicBlobEndpoint must be an absolute http(s) URI.");
            }

            return;
        }

        if (options.CreateContainerIfNotExists)
        {
            failures.Add("PhotoStorage:CreateContainerIfNotExists is accepted only with the Azurite emulator.");
        }

        if (!string.IsNullOrWhiteSpace(options.EmulatorPublicBlobEndpoint))
        {
            failures.Add("PhotoStorage:EmulatorPublicBlobEndpoint is accepted only with the Azurite emulator.");
        }
    }

    internal static bool IsEmulatorConnectionString(string connectionString)
    {
        var builder = new DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = connectionString;
        }
        catch (ArgumentException)
        {
            return false;
        }

        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (builder.TryGetValue("UseDevelopmentStorage", out var dev)
            && string.Equals(Convert.ToString(dev, culture), "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return builder.TryGetValue("AccountName", out var account)
            && string.Equals(
                Convert.ToString(account, culture),
                PhotoStorageOptions.EmulatorAccountName,
                StringComparison.Ordinal);
    }

    [GeneratedRegex("^[a-z0-9](?!.*--)[a-z0-9-]{1,61}[a-z0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerNamePattern();
}
