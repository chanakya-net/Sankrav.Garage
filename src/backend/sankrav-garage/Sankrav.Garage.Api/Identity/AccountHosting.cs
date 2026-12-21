using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Identity.AspNetCore;
using Sankrav.Identity.Client;

namespace Sankrav.Garage.Api.Identity;

internal static class AccountHosting
{
    internal static void AddAccounts(this IServiceCollection services, IConfiguration config, IHostEnvironment environment)
    {
        var section = config.GetRequiredSection("GarageIdentity");
        var settings = section.Get<IdentitySettings>() ?? throw new InvalidOperationException("GarageIdentity is required.");
        var local = environment.IsDevelopment() || environment.IsEnvironment("Testing");
        services.AddSingleton(settings);
        services.AddSankravIdentity(section, new IdentityWebRoutes(["/app", "/workshop-setup", "/app-return"], "/sign-in", "/sign-in"));
        services.AddOptions<IdentityClientOptions>()
            .Validate(o => settings.Valid(o, local), "Invalid Garage Account settings.").ValidateOnStart();
        var keys = services.AddDataProtection().SetApplicationName($"Sankrav.Garage.{environment.EnvironmentName}.{section["ClientId"]}");
        if (!string.IsNullOrWhiteSpace(settings.KeyDirectory))
        {
            keys.PersistKeysToFileSystem(new DirectoryInfo(settings.KeyDirectory));
        }

        services.AddAntiforgery(o =>
        {
            o.Cookie.Name = "__Host-garage-csrf";
            o.Cookie.Path = "/";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.AddSingleton<IIdentityCredentialSource, GarageCredentials>();
        services.AddSingleton<ISignOutTokens, SignOutTokens>();
        services.AddSingleton<StatusGate>();
        services.AddScoped<AccountState>();
        services.AddScoped<SessionEvidence>();
        services.AddScoped<EvidenceWriter>();
        services.AddScoped<AccountCheck>();
        services.AddScoped<Admission>();
        services.AddScoped<ProtectionGate>();
        services.AddScoped<AppAttempts>();
        services.AddScoped<AppCorrelation>();
        services.AddScoped<Completion>();
        services.AddScoped<IIdentityAttemptStore, BrowserAttempts>();
        services.AddScoped<IIdentityCompletion, Completion>();
        services.AddScoped<IIdentityFailureCompletion, Completion>();
        services.AddScoped<IIdentityInvitationCompletion, Completion>();
        services.AddScoped<StartLimit>();
        RegisterDelivery(services, section, local);
    }

    private static void RegisterDelivery(IServiceCollection services, IConfiguration section, bool local)
    {
        services.AddScoped<InvitationDelivery>();
        services.AddScoped<AccountEffects>();
        services.AddScoped<AccountInbox>();
        services.AddScoped<IIdentityInbox>(sp => sp.GetRequiredService<AccountInbox>());
        services.AddScoped<AccountMaintenance>();
        if (!local || !section.GetValue<bool>("DisableWorker"))
        {
            services.AddHostedService<AccountWorker>();
        }
    }

    internal static void UseAccounts(this WebApplication app)
    {
        var port = app.Services.GetRequiredService<IdentitySettings>().ReceiverPort;
        var origin = app.Services.GetRequiredService<IOptions<IdentityClientOptions>>().Value.PublicOrigin;
        app.Use(async (http, next) =>
        {
            var request = http.Request;
            var receiver = request.Path.StartsWithSegments("/internal/identity");
            if (receiver != (http.Connection.LocalPort == port))
            {
                http.Response.StatusCode = 404;
                return;
            }

            if (request.Path.StartsWithSegments("/api/identity"))
            {
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (!request.IsHttps || !string.Equals("https://" + request.Host, origin, StringComparison.OrdinalIgnoreCase)
                    || request.Headers.Origin.Count > 1
                    || request.Headers.Origin.Count == 1 && !string.Equals(request.Headers.Origin[0], origin,
                        StringComparison.OrdinalIgnoreCase))
                {
                    http.Response.StatusCode = 400;
                    return;
                }

                if (IsStart(request) && (!await http.RequestServices.GetRequiredService<StartLimit>().CheckAsync(http)
                    || !await BindBrowserAsync(http)))
                {
                    return;
                }
            }

            await next();
        });
        app.MapSankravIdentityWeb("/api/identity");
        app.MapSankravIdentityReceivers();
    }

    private static async Task<bool> BindBrowserAsync(HttpContext http)
    {
        var request = http.Request;
        if (string.Equals(request.Path.Value?.TrimEnd('/'), "/api/identity/invitation", StringComparison.OrdinalIgnoreCase)
            && request.Headers["X-Garage-Shared-Device"] == "true")
        {
            http.RequestServices.GetRequiredService<AppCorrelation>().Start = AppCorrelation.SharedJoin;
            return true;
        }

        var cookie = request.Cookies[AppAttempts.Cookie];
        if (!AppAttempts.Valid(cookie) || !request.HasJsonContentType()
            || !string.Equals(request.Path.Value?.TrimEnd('/'), "/api/identity/start", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Inspect only the bounded start flags. The package still validates the exact request and CSRF token.
        var bytes = new byte[2049];
        request.EnableBuffering(2049, 2049);
        var size = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, http.RequestAborted);
        request.Body.Position = 0;
        if (size < bytes.Length)
        {
            try
            {
                using var body = System.Text.Json.JsonDocument.Parse(bytes.AsMemory(0, size));
                var root = body.RootElement;
                if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("returnPage", out var page)
                    && page.ValueKind == System.Text.Json.JsonValueKind.String && page.GetString() == "/app-return")
                {
                    var hash = http.RequestServices.GetRequiredService<IOpaqueTokenPrimitives>().HashToken(cookie!);
                    var shared = root.TryGetProperty("sharedDevice", out var flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True;
                    var fresh = root.TryGetProperty("forceFresh", out var force) && force.ValueKind == System.Text.Json.JsonValueKind.True;
                    http.RequestServices.GetRequiredService<AppCorrelation>().Start = shared ? hash + "!" : fresh ? hash + "+" : hash;
                }

                return true;
            }
            catch (System.Text.Json.JsonException)
            {
                // Return the same neutral malformed-request response as the package.
            }
        }

        http.Response.StatusCode = 400;
        return false;
    }

    private static bool IsStart(HttpRequest request)
    {
        var path = request.Path.Value?.TrimEnd('/');
        return string.Equals(path, "/api/identity/start", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, "/api/identity/invitation", StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class StartLimit(
    IAtomicRateLimitStore store, RateLimitKeyHasher keys, IOptions<RateLimitOptions> options, TimeProvider clock)
{
    internal async Task<bool> CheckAsync(HttpContext http)
    {
        if (!options.Value.Enabled)
        {
            return true;
        }

        var ip = RateLimitKeyHasher.NormalizeIp(http.Connection.RemoteIpAddress);
        var budgets = keys.HashKeys($"ip:{ip}").Select(key => new RateBudget("identity.start", key, 30, 300, 60)).ToList();
        try
        {
            var result = await store.AcquireAsync(budgets, clock.GetUtcNow(), http.RequestAborted);
            if (!result.Allowed)
            {
                http.Response.StatusCode = 429;
                http.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            }

            return result.Allowed;
        }
        catch (RateLimitStoreUnavailableException)
        {
            http.Response.StatusCode = 503;
            return false;
        }
    }
}
