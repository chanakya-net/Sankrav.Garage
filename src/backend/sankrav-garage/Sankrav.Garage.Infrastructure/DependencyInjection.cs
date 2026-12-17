using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Customers.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Application.Features.Photos.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Infrastructure.Notifications;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Persistence.Repositories;
using Sankrav.Garage.Infrastructure.RateLimiting;
using Sankrav.Garage.Infrastructure.Security;
using Sankrav.Garage.Infrastructure.Storage;

namespace Sankrav.Garage.Infrastructure;

public static class DependencyInjection
{
    public const int DefaultMaxPoolSize = 12;

    public static IServiceCollection AddGarageInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString("GarageDatabase");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:GarageDatabase must be configured.");
        }

        var normalizedConnectionString = EnforcePoolBudget(connectionString);
        var dataSource = new NpgsqlDataSourceBuilder(normalizedConnectionString).Build();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(dataSource);
        services.AddDbContext<GarageDbContext>(options =>
            options
                .UseNpgsql(dataSource, npgsql =>
                {
                    npgsql.MigrationsAssembly(typeof(GarageDbContext).Assembly.FullName);
                    npgsql.CommandTimeout(15);
                })
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(RowLockCommandInterceptor.Instance));

        AddOptions(services, configuration);
        AddServices(services);
        AddPhotoStorage(services, configuration);
        return services;
    }

    private static void AddOptions(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DatabaseLockOptions>()
            .Bind(configuration.GetSection(DatabaseLockOptions.SectionName))
            .Validate(opts => !opts.Validate().Any(), "DatabaseLocks values must be between 1ms and 1min.")
            .ValidateOnStart();

        services.AddOptions<DatabaseSecurityOptions>()
            .Bind(configuration.GetSection(DatabaseSecurityOptions.SectionName));

        services.AddOptions<PhotoStorageOptions>()
            .Bind(configuration.GetSection(PhotoStorageOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PhotoStorageOptions>, PhotoStorageOptionsValidator>();
    }

    private static void AddServices(IServiceCollection services)
    {
        services.AddSingleton<DatabaseLockTimeouts>();
        services.AddSingleton<IPasswordHashing>(_ => new BcryptPasswordHashing(12));
        services.AddSingleton<IOpaqueTokenPrimitives, OpaqueTokenPrimitives>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddSingleton<IAuthEmailSender, MailKitAuthEmailSender>();
        services.AddSingleton<IAtomicRateLimitStore, PostgresRateLimitStore>();

        services.AddScoped<ILiveSessionAuthority, LiveSessionAuthority>();
        services.AddScoped<IAuthPersistence, AuthPersistence>();
        services.AddScoped<IWorkshopPersistence, WorkshopPersistence>();
        services.AddScoped<ICustomerPersistence, CustomerPersistence>();
        services.AddScoped<IJobPersistence, JobPersistence>();
        services.AddScoped<IPhotoPersistence, PhotoPersistence>();

        services.AddHostedService<RuntimeRoleGuard>();
    }

    // Registered by concrete type, not a factory, so Wolverine can build handlers without service location.
    // Options validation still refuses a missing or unsafe configuration at startup.
    private static void AddPhotoStorage(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PhotoRetentionOptions>().Bind(configuration.GetSection(PhotoRetentionOptions.SectionName));
        var provider = configuration.GetSection(PhotoStorageOptions.SectionName)[nameof(PhotoStorageOptions.Provider)];
        if (string.Equals(provider, PhotoStorageOptions.AzureBlobProvider, StringComparison.Ordinal))
        {
            services.AddSingleton<IPhotoBlobStore, AzureBlobPhotoStore>();
            services.AddSingleton<OrphanPhotoCleanup>();
            services.AddHostedService<OrphanPhotoCleanupWorker>();
            services.AddSingleton<PhotoRetention>();
            services.AddHostedService<PhotoRetentionWorker>();
        }
        else
        {
            services.AddSingleton<IPhotoBlobStore, DisabledPhotoBlobStore>();
        }
    }

    internal static string EnforcePoolBudget(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (builder.MaxPoolSize > DefaultMaxPoolSize || builder.MaxPoolSize == 100)
        {
            builder.MaxPoolSize = DefaultMaxPoolSize;
        }

        return builder.ConnectionString;
    }
}
