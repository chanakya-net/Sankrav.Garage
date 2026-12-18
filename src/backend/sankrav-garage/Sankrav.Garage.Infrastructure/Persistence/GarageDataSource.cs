using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Sankrav.Garage.Infrastructure.Persistence;

internal static class GarageDataSource
{
    private static readonly TokenRequestContext Postgres = new(["https://ossrdbms-aad.database.windows.net/.default"]);

    internal static NpgsqlDataSourceBuilder Builder(IConfiguration configuration, string? designFallback = null)
    {
        if (!configuration.GetValue<bool>("Database:UseEntraAuth"))
        {
            var local = configuration.GetConnectionString("GarageDatabase") ?? designFallback;
            if (string.IsNullOrWhiteSpace(local))
            {
                throw new InvalidOperationException("ConnectionStrings:GarageDatabase must be configured.");
            }

            return new NpgsqlDataSourceBuilder(DependencyInjection.EnforcePoolBudget(local));
        }

        var settings = EntraSettings(configuration);
        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString);
        ConfigureEntra(builder, configuration);
        return builder;
    }

    internal static void ConfigureEntra(NpgsqlDataSourceBuilder builder, IConfiguration configuration)
    {
        var clientId = Required(configuration, "AZURE_CLIENT_ID");
        var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
        builder.UsePeriodicPasswordProvider(
                async (_, cancellation) => (await credential.GetTokenAsync(Postgres, cancellation)).Token,
                TimeSpan.FromMinutes(5),
                TimeSpan.FromSeconds(5));
    }

    internal static NpgsqlConnectionStringBuilder EntraSettings(IConfiguration configuration)
    {
        var host = Required(configuration, "Database:Host");
        if (Uri.CheckHostName(host) != UriHostNameType.Dns ||
            !host.EndsWith(".postgres.database.azure.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Database:Host must be an Azure PostgreSQL DNS name.");
        }

        return new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = configuration.GetValue("Database:Port", 5432),
            Database = Required(configuration, "Database:Database"),
            Username = Required(configuration, "Database:Username"),
            SslMode = SslMode.VerifyFull,
            MaxPoolSize = Math.Min(configuration.GetValue("Database:MaxPoolSize", 12), DependencyInjection.DefaultMaxPoolSize),
        };
    }

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"{key} must be configured for Entra authentication.");
}
