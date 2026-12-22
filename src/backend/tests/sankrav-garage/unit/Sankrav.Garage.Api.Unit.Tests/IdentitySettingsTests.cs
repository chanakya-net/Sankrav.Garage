using Microsoft.Extensions.Options;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Infrastructure.Observability;
using Sankrav.Identity.Client;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class IdentitySettingsTests
{
    [Theory]
    [InlineData("registration")]
    [InlineData("public-test")]
    [InlineData("port")]
    [InlineData("public-receiver")]
    [InlineData("off-origin")]
    [InlineData("missing-keys")]
    [InlineData("scopes")]
    [InlineData("mfa")]
    [InlineData("package-email-rule")]
    [InlineData("no-workload")]
    [InlineData("no-certificate")]
    [InlineData("test-publisher")]
    public void UnsafeDeploymentIsRejected(string defect)
    {
        var (settings, client) = Hosted();
        Assert.True(settings.Valid(client, false));
        switch (defect)
        {
            case "registration":
                client.ClientId = "garage-android-test";
                break;
            case "public-test":
                client.Issuer = "https://accounts.sankrav.test";
                break;
            case "port":
                client.ReceiverOrigin += ":8444";
                break;
            case "public-receiver":
                client.ReceiverOrigin = client.PublicOrigin;
                break;
            case "off-origin":
                settings.Channels["android"].ReturnLink = "https://other.example/app-return/android";
                break;
            case "missing-keys":
                settings.KeyDirectory = "";
                break;
            case "scopes":
                client.Scopes = ["openid"];
                break;
            case "mfa":
                client.RequiredMethods = ["mfa"];
                break;
            case "package-email-rule":
                // With this rule the package refuses every invitation. AccountCheck requires the email instead.
                client.RequireVerifiedEmail = true;
                break;
            case "no-workload":
                settings.Workload = "";
                break;
            case "no-certificate":
                settings.ClientCertificate = "tls.crt";
                break;
            case "test-publisher":
                settings.Publisher = "https://publisher.sankrav.test";
                break;
        }

        Assert.False(settings.Valid(client, false));
    }

    [Fact]
    public async Task CredentialAllowlistRejectsUnexpectedNamesAndMalformedContents()
    {
        var (settings, client) = Hosted();
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            settings.SecretDirectory = directory.FullName;
            var source = new GarageCredentials(settings, Options.Create(client));
            var reference = client.CredentialReferences.Invitations!;
            var path = Path.Combine(directory.FullName, reference);
            foreach (var invalid in new[] { "", "abc\ndef", new string('v', 4097) })
            {
                await File.WriteAllTextAsync(path, invalid);
                await Assert.ThrowsAsync<IdentityClientException>(() => source.GetAsync(reference, default).AsTask());
            }

            await File.WriteAllTextAsync(path, new string('x', 64));
            Assert.Equal(64, (await source.GetAsync(reference, default)).Length);
            await Assert.ThrowsAsync<IdentityClientException>(() => source.GetAsync("../" + reference, default).AsTask());
            await Assert.ThrowsAsync<IdentityClientException>(() => source.GetAsync("tls.key", default).AsTask());
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void RedactsAppAndJoinFragmentsAndCallbackDetails()
    {
        var redactor = new LogEventRedactor();
        foreach (var prefix in new[] { "/join#", "/app-return/android#", "signOutToken=", "tab_secret:", "handoff=",
            "state=", "verifier=", "returnCode=", "csrf=", "/api/identity/callback?error_description=" })
        {
            Assert.DoesNotContain("private-value", redactor.ScrubText(prefix + "private-value"), StringComparison.Ordinal);
        }
    }

    private static (IdentitySettings, IdentityClientOptions) Hosted()
    {
        var client = new IdentityClientOptions
        {
            Product = "garage",
            ClientId = "garage-web-production",
            CallbackPath = "/api/identity/callback",
            LogoutReturnPath = "/auth/logout-callback",
            Issuer = "https://account.example",
            PublicOrigin = "https://garage.example",
            ReceiverOrigin = "https://receiver.example",
            RequiredMethods = [],
            Scopes = ["openid", "profile", "email"],
            CredentialReferences = new() { Invitations = "identity--product-invitation--garage-web-production" },
        };
        var settings = new IdentitySettings { SecretDirectory = Path.GetTempPath(), KeyDirectory = Path.GetTempPath() };
        (settings.Publisher, settings.Workload) = ("https://publisher.example", "garage-production");
        (settings.ClientCertificate, settings.ClientPrivateKey) = ("/run/garage-client/tls.crt", "/run/garage-client/tls.key");
        settings.Channels.Add("android", new IdentitySettings.Channel { ReturnLink = client.PublicOrigin + "/app-return/android" });
        return (settings, client);
    }
}
