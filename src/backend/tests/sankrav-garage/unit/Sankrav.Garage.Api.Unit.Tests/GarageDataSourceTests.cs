using Microsoft.Extensions.Configuration;
using Npgsql;
using Sankrav.Garage.Infrastructure.Persistence;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class GarageDataSourceTests
{
    [Fact]
    public void EntraRequiresVerifiedTlsAndCapsPoolWithoutCopyingLocalCredentials()
    {
        using var configuration = new ConfigurationManager
        {
            ["Database:Host"] = "example.postgres.database.azure.com",
            ["Database:Username"] = "garage_app",
            ["Database:Database"] = "sankrav_garage",
            ["Database:MaxPoolSize"] = "60",
            ["ConnectionStrings:GarageDatabase"] = "Host=localhost;Password=unused",
        };
        var settings = GarageDataSource.EntraSettings(configuration);
        Assert.Equal(SslMode.VerifyFull, settings.SslMode);
        Assert.Equal(12, settings.MaxPoolSize);
        Assert.Equal(5432, settings.Port);
        Assert.Null(settings.Password);
        Assert.Equal("garage_app", settings.Username);
    }

    [Fact]
    public void MissingEntraSettingsNeverFallBackToLocalConnection()
    {
        using var configuration = new ConfigurationManager
        {
            ["Database:UseEntraAuth"] = "true",
            ["ConnectionStrings:GarageDatabase"] = "Host=localhost",
        };
        Assert.Throws<InvalidOperationException>(() => GarageDataSource.Builder(configuration));
    }
}
