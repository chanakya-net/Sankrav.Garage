using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>Garage starts without a registration and collects it from Publisher later, without a restart.</summary>
[Collection("Garage Integration")]
public sealed class AssignedAccountTests(SharedPostgresFixture postgres) : IDisposable
{
    private const string Origin = "https://garage.sankrav.test";
    private const string Receiver = "https://garage-receiver.sankrav.test";
    private const string Callback = "/api/identity/callback";
    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory();
    private readonly PublisherStub _publisher = new();

    [Fact]
    public async Task StartsUnregisteredThenOpensSignInAndReportsTheFirstOne()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = Factory(db);
        var runtime = factory.Services.GetRequiredService<IdentityRuntime>();
        var assigned = factory.Services.GetRequiredService<AssignedAccount>();
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/health")).StatusCode);
        using var probe = new HttpRequestMessage(HttpMethod.Head, Callback);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(probe)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StartAsync(browser, "/api/identity/start"));
        var app = new AppStart("android", new string('a', 43), Guid.NewGuid(), false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.PostAsJsonAsync("/api/identity/app/start", app)).StatusCode);

        _publisher.Assign("garage-web-local", generation: 0);
        await runtime.RefreshAsync(default);
        Assert.Null(assigned.Current);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StartAsync(browser, "/api/identity/start"));

        _publisher.Assign("garage-web-local", generation: 3);
        await runtime.RefreshAsync(default);
        await assigned.ReportAsync(default);
        Assert.Null(_publisher.SignInReport);
        Assert.Equal(HttpStatusCode.NotFound, await StartAsync(browser, "/auth/identity/start"));

        var owner = await new GarageActors(factory).CreateOwnerWithWorkshopAsync("Owner", "owner@example.test", "Motors");
        await assigned.ReportAsync(default);
        Assert.True(_publisher.SignInReport);
        var staff = await new GarageActors(factory).AddStaffAsync(owner, "Asha", "asha@example.test", WorkshopRole.Adviser);
        Assert.Equal(WorkshopRole.Adviser, staff.Session.ActiveWorkshop?.Role);
    }

    [Fact]
    public async Task BackgroundCallsWaitForARegistrationAndIgnoreAnotherProducts()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = Factory(db);
        var assigned = factory.Services.GetRequiredService<AssignedAccount>();
        var request = new StatusRequest([new Binding("person", "session")]);
        var failure = await Assert.ThrowsAsync<IdentityClientException>(() => assigned.CheckAsync(request, default));
        Assert.True(ProviderCall.Transient(failure));

        _publisher.Assign("garage-android", generation: 4);
        await factory.Services.GetRequiredService<IdentityRuntime>().RefreshAsync(default);
        Assert.Null(assigned.Current);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StartAsync(browser, "/api/identity/start"));
    }

    private static async Task<HttpStatusCode> StartAsync(HttpClient browser, string path)
    {
        using var response = await browser.PostAsJsonAsync(path, new { tabDigest = new string('a', 43), returnPage = "/app" });
        return response.StatusCode;
    }

    private GarageApiFactory Factory(ClonedGarageDatabase db)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=garage", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var (pem, secret) = (Path.Combine(_keys.FullName, "tls.crt"), Path.Combine(_keys.FullName, "tls.key"));
        File.WriteAllText(pem, certificate.ExportCertificatePem());
        File.WriteAllText(secret, key.ExportPkcs8PrivateKeyPem());
        return new GarageApiFactory(db)
        {
            Configure = host =>
            {
                host.UseSetting("GarageIdentity:Publisher", PublisherStub.Address);
                host.UseSetting("GarageIdentity:Workload", PublisherStub.Workload);
                host.UseSetting("GarageIdentity:ClientCertificate", pem);
                host.UseSetting("GarageIdentity:ClientPrivateKey", secret);
                host.ConfigureServices(services =>
                    services.AddHttpClient("SankravBinding").ConfigurePrimaryHttpMessageHandler(() => _publisher));
            },
        };
    }

    public void Dispose()
    {
        _publisher.Dispose();
        _keys.Delete(true);
    }

    private sealed class PublisherStub : HttpMessageHandler
    {
        internal const string Address = "https://publisher.sankrav.test:8443";
        internal const string Workload = "garage-test";
        private object? _profile;
        private Dictionary<string, string> _secrets = [];

        internal bool? SignInReport { get; private set; }

        internal void Assign(string client, long generation)
        {
            string[] names = ["identity--code-redemption--" + client, "identity--product-invitation--" + client,
                "identity--status-query--garage", "identity--product-signal--garage", "identity--event-delivery--garage"];
            _secrets = names.ToDictionary(n => n, n => n.PadRight(64, 'x'));
            _profile = new
            {
                candidateId = Guid.NewGuid(),
                workload = Workload,
                generation,
                active = generation > 0,
                issuer = "https://accounts.sankrav.test:8443",
                product = "garage",
                clientId = client,
                redirectUri = Origin + Callback,
                logoutUri = Origin + "/auth/logout-callback",
                eventEndpoint = Receiver + "/internal/identity/events",
                backchannelLogoutUri = Receiver + "/internal/identity/backchannel-logout",
                scopes = new[] { "openid", "profile", "email" },
                invitations = true,
                eventConfirmation = false,
                versions = _secrets.ToDictionary(p => p.Key, p => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(p.Value)))),
            };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Assert.Equal(Address, uri.GetLeftPart(UriPartial.Authority));
            if (uri.AbsolutePath == "/binding")
            {
                return _profile is null ? new(HttpStatusCode.NoContent)
                    : new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { _profile }) };
            }

            if (uri.Segments[^1] != "ack")
            {
                return new(HttpStatusCode.OK) { Content = new StringContent(_secrets[uri.Segments[^1]]) };
            }

            var receipt = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            if (receipt.GetProperty("smoke") is { ValueKind: JsonValueKind.True or JsonValueKind.False } report)
            {
                SignInReport = report.GetBoolean();
            }

            return new(HttpStatusCode.NoContent);
        }
    }
}
