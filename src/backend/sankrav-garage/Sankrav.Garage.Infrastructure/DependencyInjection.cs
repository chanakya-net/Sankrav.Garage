using MessageBridge.Publisher;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Customers.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Application.Features.Messages.Abstractions;
using Sankrav.Garage.Application.Features.Photos.Abstractions;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Infrastructure.Documents;
using Sankrav.Garage.Application.Features.Push.Abstractions;
using Sankrav.Garage.Infrastructure.Notifications;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;
using Sankrav.Garage.Infrastructure.Notifications.Push;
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
        // First of all hosted services (they start in registration order; the API host registers its own workers
        // after this call): when the guard refuses the database role, startup fails before any worker has run a query.
        services.AddHostedService<RuntimeRoleGuard>();

        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var builder = GarageDataSource.Builder(configuration);

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_ => builder.Build());
        services.AddDbContext<GarageDbContext>((provider, options) =>
            options
                .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), npgsql =>
                {
                    npgsql.MigrationsAssembly(typeof(GarageDbContext).Assembly.FullName);
                    npgsql.CommandTimeout(15);
                })
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(RowLockCommandInterceptor.Instance));

        AddOptions(services, configuration);
        AddServices(services);
        AddPhotoStorage(services, configuration);
        AddPush(services, configuration);
        AddMessaging(services, configuration);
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

        services.AddOptions<DocumentOptions>()
            .Bind(configuration.GetSection(DocumentOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }

    private static void AddServices(IServiceCollection services)
    {
        services.AddSingleton<DatabaseLockTimeouts>();

        services.AddSingleton<IOpaqueTokenPrimitives, OpaqueTokenPrimitives>();
        services.AddSingleton<IDocumentAccessCodePrimitives, DocumentAccessCodePrimitives>();
        services.AddSingleton<IDocumentRenderer, QuestPdfDocumentRenderer>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddSingleton<IAuthEmailSender, MailKitAuthEmailSender>();
        services.AddSingleton<IAtomicRateLimitStore, PostgresRateLimitStore>();

        services.AddScoped<ILiveSessionAuthority, LiveSessionAuthority>();
        services.AddScoped<IAuthPersistence, AuthPersistence>();
        services.AddScoped<IWorkshopPersistence, WorkshopPersistence>();
        services.AddScoped<ICustomerPersistence, CustomerPersistence>();
        services.AddScoped<IJobPersistence, JobPersistence>();
        services.AddScoped<IPhotoPersistence, PhotoPersistence>();
        services.AddScoped<IDocumentPersistence, DocumentPersistence>();
        services.AddScoped<IJobWorkPersistence, JobWorkPersistence>();
        services.AddScoped<IApprovalPersistence, ApprovalPersistence>();
        services.AddScoped<JobMessageTriggers>();
        services.AddScoped<ApprovalMessageLookup>();
        services.AddScoped<IJobMessagePersistence, JobMessagePersistence>();
        services.AddSingleton<IApprovalIdentityPrimitives, ApprovalIdentityPrimitives>();
        services.AddSingleton<IApprovalPageRenderer, ApprovalPageRenderer>();

        services.AddSingleton<DocumentLinkCleanup>();
        services.AddHostedService<DocumentLinkCleanupWorker>();
        services.AddSingleton<ApprovalExpiry>();
        services.AddHostedService<ApprovalExpiryWorker>();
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
            services.AddSingleton<IDocumentBlobStore, AzureBlobDocumentStore>();
            services.AddSingleton<OrphanPhotoCleanup>();
            services.AddHostedService<OrphanPhotoCleanupWorker>();
            services.AddSingleton<OrphanDocumentBlobCleanup>();
            services.AddHostedService<OrphanDocumentBlobCleanupWorker>();
            services.AddSingleton<PhotoRetention>();
            services.AddHostedService<PhotoRetentionWorker>();
        }
        else
        {
            services.AddSingleton<IPhotoBlobStore, DisabledPhotoBlobStore>();
            services.AddSingleton<IDocumentBlobStore, DisabledDocumentBlobStore>();
        }
    }

    // Phones can always register; pushes are sent (and the dispatcher runs) only when Firebase is configured.
    private static void AddPush(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PushOptions>()
            .Bind(configuration.GetSection(PushOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PushOptions>, PushOptionsValidator>();
        services.AddScoped<IPushBindingPersistence, PushBindingPersistence>();
        services.AddScoped<PushDispatchStore>();
        services.AddSingleton<PushDispatcher>();
        if (PushOptions.IsFirebaseConfiguredIn(configuration))
        {
            services.AddSingleton<IPushSender, FirebasePushSender>();
            services.AddHostedService<PushDispatchWorker>();
        }
        else
        {
            services.AddSingleton<IPushSender, DisabledPushSender>();
        }
    }

    // Off unless Messaging:Enabled is true. Then the publisher is not even registered.
    private static void AddMessaging(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(MessagingOptions.SectionName);
        services.AddOptions<MessagingOptions>().Bind(section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<MessagingOptions>, MessagingOptionsValidator>();
        services.AddSingleton<MessagingConnectionCheck>();
        services.AddScoped<MessageTemplateCatalog>();
        services.AddScoped<IMessageTemplateCatalog, MessageTemplateCatalog>();
        services.AddScoped<JobMessageDispatchStore>();
        services.AddSingleton<JobMessageDispatcher>();
        if (!MessagingOptions.IsEnabledIn(configuration))
        {
            services.AddSingleton<ICustomerMessaging, DisabledCustomerMessaging>();
            return;
        }

        var settings = section.Get<MessagingOptions>()!;
        services.AddMessageBridgePublisher(publisher =>
        {
            publisher.ApplicationOnly = true;
            publisher.UtilityApplication = settings.ApplicationId;
            publisher.EnvironmentPrefix = settings.EnvironmentPrefix;
            publisher.UtilityConnectionVariable = MessagingOptions.ConnectionVariable;
            publisher.UtilityKeyVariable = MessagingOptions.EncryptionKeyVariable;
        });
        services.AddSingleton<ICustomerMessaging, SankravMessaging>();
        services.AddHostedService<MessageTemplateWorker>();
        services.AddHostedService<JobMessageWorker>();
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
