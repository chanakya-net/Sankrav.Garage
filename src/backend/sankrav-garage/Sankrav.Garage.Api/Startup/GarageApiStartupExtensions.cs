using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Identity;
using Sankrav.Garage.Api.Observability;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Infrastructure;
using Sankrav.Garage.Infrastructure.Observability;
using Sankrav.Garage.Infrastructure.Security;

namespace Sankrav.Garage.Api.Startup;

internal static class GarageApiStartupExtensions
{
    public static IServiceCollection AddGarageApiHost(
        this IServiceCollection services,
        IConfiguration config,
        IHostEnvironment environment)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<ISafeErrorFactory, SafeErrorFactory>();
        services.AddSingleton<ISafeDiagnosticWriter, SafeDiagnosticWriter>();
        services.AddScoped<ICurrentStaffContext, HttpCurrentStaffContext>();

        services.AddOptions<RateLimitOptions>().Bind(config.GetSection(RateLimitOptions.SectionName));
        services.AddSingleton<RateLimitKeyHasher>();

        services.AddGarageApplication();
        services.AddGarageInfrastructure(config);
        services.AddAccounts(config, environment);

        // After AddGarageInfrastructure, whose RuntimeRoleGuard must start before any worker.
        services.AddHostedService<RateLimitCleanupWorker>();

        var useStatic = string.Equals(
            Environment.GetEnvironmentVariable("GARAGE_PREGENERATED_HANDLERS"),
            "1",
            StringComparison.Ordinal);
        services.AddGarageWolverine(typeof(Application.DependencyInjection).Assembly, environment, useStatic);

        services.AddGarageAuthentication(config);
        services.AddGarageForwardedHeaders(config);
        services.AddGarageTelemetry();
        services.AddGarageControllers();

        return services;
    }

    public static WebApplication UseGarageApiPipeline(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                if (context.Response.StatusCode == 503 && !context.Response.Headers.ContainsKey("Retry-After"))
                {
                    context.Response.Headers.RetryAfter = "5";
                }

                context.Response.Headers.XContentTypeOptions = "nosniff";
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.Pragma = "no-cache";
                if (string.IsNullOrEmpty(context.Response.Headers.ContentSecurityPolicy))
                {
                    context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
                }

                return Task.CompletedTask;
            });
            await next();
        });
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAccounts();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        return app;
    }

    private static void AddGarageControllers(this IServiceCollection services)
    {
        // Minimal Identity endpoints and MVC refresh responses share the same role names.
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddControllers(options =>
        {
            options.Filters.Add<RateLimitActionFilter>();
            options.Filters.Add<GaragePermissionFilter>();
        })
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });
    }

    private static void AddGarageAuthentication(this IServiceCollection services, IConfiguration config)
    {
        var jwtSection = config.GetSection(JwtOptions.SectionName);
        var signingKey = jwtSection["SigningKey"] ?? string.Empty;
        if (signingKey.Length < 32)
        {
            throw new InvalidOperationException("Jwt:SigningKey must be configured and at least 32 characters.");
        }

        var issuer = jwtSection["Issuer"] ?? "sankrav-garage";
        var audience = jwtSection["Audience"] ?? "sankrav-garage-pwa";

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(15),
                    NameClaimType = GarageClaimTypes.Subject,
                    RoleClaimType = GarageClaimTypes.WorkshopRole,
                };

                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = ValidateSessionLiveAsync,
                };
            });
    }

    private static async Task ValidateSessionLiveAsync(TokenValidatedContext context)
    {
        if (!SessionClaimsReader.TryRead(context.Principal, out var claims) || claims is null)
        {
            context.Fail("Invalid session claims.");
            return;
        }

        var authority = context.HttpContext.RequestServices.GetRequiredService<ILiveSessionAuthority>();
        var result = await authority.ValidateAsync(claims, context.HttpContext.RequestAborted);
        if (!result.IsValid)
        {
            context.Fail("Session is revoked or membership changed.");
            return;
        }

        context.HttpContext.Items[SessionClaimsReader.LiveAuthorityItemKey] = result;
    }

    private static void AddGarageForwardedHeaders(this IServiceCollection services, IConfiguration config)
    {
        var forwardLimit = config.GetValue("Proxy:ForwardLimit", 1);
        var trustPrivateNetworks = config.GetValue("Proxy:TrustPrivateNetworks", false);
        var knownProxies = config.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [];
        var knownNetworks = config.GetSection("Proxy:KnownNetworks").Get<string[]>() ?? [];

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
                | ForwardedHeaders.XForwardedHost;
            options.ForwardLimit = forwardLimit;

            if (trustPrivateNetworks)
            {
                options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("10.0.0.0"), 8));
                options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("172.16.0.0"), 12));
                options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("192.168.0.0"), 16));
            }

            foreach (var proxy in knownProxies)
            {
                if (IPAddress.TryParse(proxy, out var ip))
                {
                    options.KnownProxies.Add(ip);
                }
            }

            foreach (var cidr in knownNetworks)
            {
                if (System.Net.IPNetwork.TryParse(cidr, out var network))
                {
                    options.KnownIPNetworks.Add(network);
                }
            }
        });
    }
}
