using Microsoft.Extensions.Options;
using Sankrav.Identity.Client;

namespace Sankrav.Garage.Infrastructure.Identity;

internal sealed class IdentitySettings
{
    public string Issuer { get; set; } = "";
    public string PublicOrigin { get; set; } = "";
    public string SecretDirectory { get; set; } = "";
    public string KeyDirectory { get; set; } = "";
    public bool AdmissionPaused { get; set; }
    public int ReceiverPort { get; set; } = 8081;
    public int RetentionDays { get; set; } = 37;
    public Dictionary<string, Channel> Channels { get; set; } = [];

    /// <summary>Set to collect the registration and its secrets from Publisher. Empty reads them from files.</summary>
    public string Publisher { get; set; } = "";
    public string Workload { get; set; } = "";
    public string ClientCertificate { get; set; } = "";
    public string ClientPrivateKey { get; set; } = "";

    public bool Assigned => Publisher.Length > 0;

    public sealed class Channel
    {
        public string ReturnLink { get; set; } = "";
    }

    public bool Valid(IdentityClientOptions client, bool local)
    {
        if (client.Product != "garage" || !client.ClientId.StartsWith("garage-web-", StringComparison.Ordinal)
            || client.ClientId.Length == "garage-web-".Length || client.CallbackPath != "/api/identity/callback"
            || client.LogoutReturnPath != "/auth/logout-callback" || client.CredentialReferences.Invitations is null
            || client.RequiredMethods.Length != 0 || client.RequireVerifiedEmail
            || !client.Scopes.SequenceEqual(["openid", "profile", "email"]) || client.StatusFreshnessSeconds != 300
            || client.ReceiverOrigin is null || ReceiverPort is < 1 or > 65535 || RetentionDays is < 1 or > 3650)
        {
            return false;
        }

        if (!local && (client.PublicOrigin == client.ReceiverOrigin || string.IsNullOrWhiteSpace(KeyDirectory)
            || !new[] { client.PublicOrigin, client.Issuer, client.ReceiverOrigin }.All(DeploymentOrigin)))
        {
            return false;
        }

        return Path.IsPathFullyQualified(SecretDirectory) && ValidAssignment(local) && Channels.ContainsKey("android")
            && Channels.All(c => c.Key.Length is > 0 and < 32 && c.Key.All(char.IsAsciiLetterLower)
                && c.Value.ReturnLink == $"{client.PublicOrigin}/app-return/{c.Key}");
    }

    private bool ValidAssignment(bool local) =>
        !Assigned || !string.IsNullOrWhiteSpace(Workload) && Path.IsPathFullyQualified(ClientCertificate)
            && Path.IsPathFullyQualified(ClientPrivateKey) && (local || DeploymentOrigin(Publisher));

    private static bool DeploymentOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsDefaultPort
        && !uri.Host.TrimEnd('.').EndsWith(".test", StringComparison.OrdinalIgnoreCase);
}

internal sealed class GarageCredentials(
    IdentitySettings settings, IOptions<IdentityClientOptions> options) : IIdentityCredentialSource
{
    public async ValueTask<string> GetAsync(string reference, CancellationToken cancellationToken)
    {
        var names = options.Value.CredentialReferences;
        if (string.IsNullOrWhiteSpace(reference) || reference != Path.GetFileName(reference)
            || !(reference == names.Redemption || reference == names.Invitations || reference == names.Status
                || reference == names.Signals || reference == names.Delivery))
        {
            throw new IdentityClientException("invalid_reference");
        }

        try
        {
            await using var file = File.OpenRead(Path.Combine(settings.SecretDirectory, reference));
            var bytes = new byte[4097];
            var length = await file.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
            if (length is 0 or > 4096 || bytes.Take(length).Any(b => b is < 33 or > 126))
            {
                throw new IdentityClientException("invalid_credential");
            }

            return System.Text.Encoding.ASCII.GetString(bytes, 0, length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IdentityClientException("missing_credential");
        }
    }
}
