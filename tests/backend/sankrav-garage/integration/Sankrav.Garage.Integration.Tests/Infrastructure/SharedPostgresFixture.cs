using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Infrastructure.Security;
using Serilog.Core;
using Serilog.Events;
using Testcontainers.PostgreSql;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

public sealed class SharedPostgresFixture : IAsyncLifetime
{
    private const string MigratorUser = "garage_migrator";
    private const string MigratorPassword = "garage_migrator_test_pw";
    private const string RuntimeUser = "garage_app";
    private const string RuntimePassword = "garage_app_test_pw";
    private const string TemplateDb = "sankrav_garage";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("postgres")
        .WithUsername(MigratorUser)
        .WithPassword(MigratorPassword)
        .WithTmpfsMount("/var/lib/postgresql/data")
        .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off", "-c", "max_connections=300")
        .Build();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();

        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await ExecAsync(admin, $"CREATE DATABASE {TemplateDb} OWNER {MigratorUser};");
        }

        // Execute the actual repository script scripts/db/local-garage-role.sql so RLS & DDL tests
        // prove the shipped role script itself enforces restricted runtime privileges.
        var roleScriptPath = FindRepoFile("scripts/db/local-garage-role.sql");
        var roleScriptBytes = await File.ReadAllBytesAsync(roleScriptPath);
        await _container.CopyAsync(roleScriptBytes, "/tmp/local-garage-role.sql");

        await RunRoleScriptAsync("bootstrap", RuntimePassword);

        var templateMigratorConn = BuildConnectionString(TemplateDb, MigratorUser, MigratorPassword, pooling: false);
        var dbOptions = new DbContextOptionsBuilder<GarageDbContext>()
            .UseNpgsql(templateMigratorConn, npgsql => npgsql.MigrationsAssembly(typeof(GarageDbContext).Assembly.FullName))
            .UseSnakeCaseNamingConvention()
            .Options;

        await using (var db = new GarageDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
        }

        await RunRoleScriptAsync("grants");

        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await ExecAsync(admin, $"ALTER DATABASE {TemplateDb} WITH ALLOW_CONNECTIONS false IS_TEMPLATE true;");
        }
    }

    private async Task RunRoleScriptAsync(string stage, string? runtimePassword = null)
    {
        var args = new List<string>
        {
            "psql",
            "-v", "ON_ERROR_STOP=1",
            "-U", MigratorUser,
            "-d", TemplateDb,
            "-v", $"stage={stage}",
        };
        if (runtimePassword is not null)
        {
            args.Add("-v");
            args.Add($"runtime_password={runtimePassword}");
        }

        args.Add("-f");
        args.Add("/tmp/local-garage-role.sql");

        var result = await _container.ExecAsync(args);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"local-garage-role.sql ({stage}) failed (exit {result.ExitCode}): {result.Stderr}");
        }
    }

    private static string FindRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Could not locate repository file '{relativePath}'.");
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    public async Task<ClonedGarageDatabase> CloneDatabaseAsync()
    {
        var dbName = $"it_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(_container.GetConnectionString());
        await admin.OpenAsync();
        await ExecAsync(admin, $"CREATE DATABASE \"{dbName}\" TEMPLATE {TemplateDb} STRATEGY FILE_COPY;");
        await ExecAsync(admin, $"GRANT CONNECT ON DATABASE \"{dbName}\" TO {RuntimeUser};");

        return new ClonedGarageDatabase(
            dbName,
            BuildConnectionString(dbName, MigratorUser, MigratorPassword, pooling: true),
            BuildConnectionString(dbName, RuntimeUser, RuntimePassword, pooling: true),
            _container.GetConnectionString());
    }

    private string BuildConnectionString(string database, string username, string password, bool pooling)
    {
        var builder = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = database,
            Username = username,
            Password = password,
            Pooling = pooling,
            MaxPoolSize = pooling ? 12 : 1,
        };
        return builder.ConnectionString;
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed class ClonedGarageDatabase(
    string databaseName,
    string migratorConnectionString,
    string runtimeConnectionString,
    string adminConnectionString) : IAsyncDisposable
{
    public string DatabaseName => databaseName;
    public string MigratorConnectionString => migratorConnectionString;
    public string RuntimeConnectionString => runtimeConnectionString;

    public async ValueTask DisposeAsync()
    {
        await using (var migratorConn = new NpgsqlConnection(migratorConnectionString))
        {
            NpgsqlConnection.ClearPool(migratorConn);
        }

        await using (var runtimeConn = new NpgsqlConnection(runtimeConnectionString))
        {
            NpgsqlConnection.ClearPool(runtimeConn);
        }
        await using var admin = new NpgsqlConnection(adminConnectionString);
        await admin.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE);", admin);
        await cmd.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("Garage Integration")]
public sealed class GarageIntegrationFixtureDefinition
    : ICollectionFixture<SharedPostgresFixture>, ICollectionFixture<SharedAzuriteFixture>;

public sealed class RecordingAuthEmailSender : IAuthEmailSender, IDisposable
{
    private readonly SemaphoreSlim _verificationSignal = new(0);
    private readonly SemaphoreSlim _resetSignal = new(0);
    private readonly SemaphoreSlim _documentCodeSignal = new(0);
    private readonly SemaphoreSlim _approvalRequestSignal = new(0);
    private readonly SemaphoreSlim _approvalDecisionSignal = new(0);

    public ConcurrentQueue<VerificationEmailMessage> Verifications { get; } = new();
    public ConcurrentQueue<PasswordResetEmailMessage> PasswordResets { get; } = new();
    public ConcurrentQueue<StaffInvitationEmailMessage> Invitations { get; } = new();
    public ConcurrentQueue<DocumentAccessCodeEmailMessage> DocumentAccessCodes { get; } = new();
    public ConcurrentQueue<ApprovalRequestEmailMessage> ApprovalRequests { get; } = new();
    public ConcurrentQueue<ApprovalDecisionEmailMessage> ApprovalDecisions { get; } = new();
    public bool SimulateOutage { get; set; }

    public Task<VerificationEmailMessage> WaitForVerificationAsync(int timeoutMs = 5000) =>
        WaitForAsync(Verifications, _verificationSignal, timeoutMs, "verification");

    public Task<PasswordResetEmailMessage> WaitForPasswordResetAsync(int timeoutMs = 5000) =>
        WaitForAsync(PasswordResets, _resetSignal, timeoutMs, "password-reset");

    public Task SendEmailVerificationAsync(VerificationEmailMessage message, CancellationToken cancellationToken)
    {
        if (SimulateOutage)
        {
            throw new InvalidOperationException("Simulated SMTP outage");
        }

        Verifications.Enqueue(message);
        _verificationSignal.Release();
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(PasswordResetEmailMessage message, CancellationToken cancellationToken)
    {
        if (SimulateOutage)
        {
            throw new InvalidOperationException("Simulated SMTP outage");
        }

        PasswordResets.Enqueue(message);
        _resetSignal.Release();
        return Task.CompletedTask;
    }

    public Task SendStaffInvitationAsync(StaffInvitationEmailMessage message, CancellationToken cancellationToken)
    {
        if (SimulateOutage)
        {
            throw new InvalidOperationException("Simulated SMTP outage");
        }

        Invitations.Enqueue(message);
        return Task.CompletedTask;
    }
    public Task<ApprovalRequestEmailMessage> WaitForApprovalRequestAsync(int timeoutMs = 5000) =>
        WaitForAsync(ApprovalRequests, _approvalRequestSignal, timeoutMs, "approval request");

    public Task SendApprovalRequestAsync(ApprovalRequestEmailMessage message, CancellationToken cancellationToken)
    {
        if (SimulateOutage)
        {
            throw new InvalidOperationException("Simulated SMTP outage");
        }

        ApprovalRequests.Enqueue(message);
        _approvalRequestSignal.Release();
        return Task.CompletedTask;
    }

    public Task SendApprovalDecisionAsync(ApprovalDecisionEmailMessage message, CancellationToken cancellationToken)
    {
        if (SimulateOutage)
        {
            throw new InvalidOperationException("Simulated SMTP outage");
        }

        ApprovalDecisions.Enqueue(message);
        _approvalDecisionSignal.Release();
        return Task.CompletedTask;
    }

    public Task<ApprovalDecisionEmailMessage> WaitForApprovalDecisionAsync(int timeoutMs = 5000) =>
        WaitForAsync(ApprovalDecisions, _approvalDecisionSignal, timeoutMs, "approval decision");

    public Task<DocumentAccessCodeEmailMessage> WaitForDocumentAccessCodeAsync(int timeoutMs = 5000) =>
        WaitForAsync(DocumentAccessCodes, _documentCodeSignal, timeoutMs, "document access code");

    /// <summary>
    /// The next message, waiting up to the timeout. The queue is the truth and the semaphore only a wake-up: a
    /// message taken straight from the queue leaves its permit behind, so a permit may arrive with nothing queued
    /// for this waiter yet (it then waits again for the rest of the time) instead of failing at once.
    /// </summary>
    private static async Task<T> WaitForAsync<T>(ConcurrentQueue<T> queue, SemaphoreSlim signal, int timeoutMs, string kind)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (queue.TryDequeue(out var message))
            {
                return message;
            }

            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0 || !await signal.WaitAsync(TimeSpan.FromMilliseconds(remaining)))
            {
                throw new TimeoutException($"Timed out waiting for async {kind} email delivery.");
            }
        }
    }

    public Task SendDocumentAccessCodeAsync(DocumentAccessCodeEmailMessage message, CancellationToken cancellationToken)
    {
        if (SimulateOutage)
        {
            throw new InvalidOperationException("Simulated SMTP outage");
        }

        DocumentAccessCodes.Enqueue(message);
        _documentCodeSignal.Release();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _verificationSignal.Dispose();
        _resetSignal.Dispose();
        _documentCodeSignal.Dispose();
        _approvalRequestSignal.Dispose();
        _approvalDecisionSignal.Dispose();
    }
}

public sealed class CapturingLogSink : ILogEventSink
{
    public ConcurrentQueue<LogEvent> Events { get; } = new();
    public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
}

public sealed class GarageApiFactory(
    ClonedGarageDatabase database,
    bool enableRateLimiting = false,
    bool useMigratorRole = false,
    bool requireRestrictedRuntimeRole = true,
    TimeProvider? timeProvider = null,
    string? photoStorageConnectionString = null) : WebApplicationFactory<Program>
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public RecordingAuthEmailSender EmailSender { get; } = new();
    public RecordingPushSender PushSender { get; } = new();
    public CapturingLogSink LogSink { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Development");

        var conn = useMigratorRole ? database.MigratorConnectionString : database.RuntimeConnectionString;
        builder.UseSetting("ConnectionStrings:GarageDatabase", conn);
        builder.UseSetting("Database:RequireRestrictedRuntimeRole", requireRestrictedRuntimeRole ? "true" : "false");
        builder.UseSetting("DatabaseLocks:Brief", "00:00:15");
        builder.UseSetting("DatabaseLocks:Standard", "00:00:20");
        builder.UseSetting("Jwt:SigningKey", "integration-test-jwt-signing-key-32-chars-minimum!");
        builder.UseSetting("Documents:AccessCodeHmacKey", "integration-test-document-access-code-hmac-key-32chars!");
        builder.UseSetting("RateLimiting:Enabled", enableRateLimiting ? "true" : "false");
        builder.UseSetting("RateLimiting:FailClosed", "true");
        if (photoStorageConnectionString is not null)
        {
            builder.UseSetting("PhotoStorage:Provider", "AzureBlob");
            builder.UseSetting("PhotoStorage:ConnectionString", photoStorageConnectionString);
            builder.UseSetting("PhotoStorage:CreateContainerIfNotExists", "true");
            builder.UseSetting("PhotoStorage:ContainerName", SharedAzuriteFixture.NewContainerName());
        }

        builder.UseSetting(
            "RateLimiting:BucketKey",
            Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()));

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IAuthEmailSender>();
            services.AddSingleton<IAuthEmailSender>(EmailSender);
            services.RemoveAll<IPushSender>();
            services.AddSingleton<IPushSender>(PushSender);
            services.RemoveAll<IPasswordHashing>();
            services.AddSingleton<IPasswordHashing>(_ => new BcryptPasswordHashing(workFactor: 4));
            services.AddSingleton<ILogEventSink>(LogSink);
            services.AddTransient<IStartupFilter, TestPeerStartupFilter>();
            if (timeProvider is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
            }
        });
    }

    public static HttpClient WithBearer(HttpClient client, string accessToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private sealed class TestPeerStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nextMiddleware) =>
            {
                if (ctx.Request.Headers.TryGetValue("X-Test-Peer", out var peer)
                    && IPAddress.TryParse(peer.ToString(), out var ip))
                {
                    ctx.Connection.RemoteIpAddress = ip;
                }

                await nextMiddleware();
            });

            next(app);

            app.Use(async (ctx, nextMiddleware) =>
            {
                if (ctx.Request.Path == "/__test/force-error")
                {
                    throw new InvalidOperationException("SECRET_FORCED_INTERNAL_FAILURE_VALUE");
                }

                await nextMiddleware();
            });
        };
    }
}
