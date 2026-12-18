using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sankrav.Garage.Infrastructure.Persistence;

public sealed class DesignTimeGarageDbContextFactory : IDesignTimeDbContextFactory<GarageDbContext>
{
    public GarageDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var fallback = Environment.GetEnvironmentVariable("GARAGE_DESIGN_CONNECTION_STRING")
            ?? "Host=localhost;Port=5432;Database=sankrav_garage;Username=garage_migrator;Password=design-time-only";
        var source = GarageDataSource.Builder(configuration, fallback);

        var options = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(source.ConnectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(GarageDbContext).Assembly.FullName);
                if (configuration.GetValue<bool>("Database:UseEntraAuth"))
                {
                    npgsql.ConfigureDataSource(builder => GarageDataSource.ConfigureEntra(builder, configuration));
                }
            })
            .UseSnakeCaseNamingConvention()
            .Options;

        return new GarageDbContext(options);
    }
}
