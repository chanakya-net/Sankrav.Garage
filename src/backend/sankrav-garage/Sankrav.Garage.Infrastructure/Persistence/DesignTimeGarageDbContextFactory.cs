using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sankrav.Garage.Infrastructure.Persistence;

public sealed class DesignTimeGarageDbContextFactory : IDesignTimeDbContextFactory<GarageDbContext>
{
    public GarageDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__GarageDatabase")
            ?? Environment.GetEnvironmentVariable("GARAGE_DESIGN_CONNECTION_STRING")
            ?? "Host=localhost;Port=5432;Database=sankrav_garage;Username=garage_migrator;Password=design-time-only";

        var options = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(GarageDbContext).Assembly.FullName))
            .UseSnakeCaseNamingConvention()
            .Options;

        return new GarageDbContext(options);
    }
}
