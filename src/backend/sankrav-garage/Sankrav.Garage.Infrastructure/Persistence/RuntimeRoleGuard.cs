using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Sankrav.Garage.Infrastructure.Persistence;

public sealed class DatabaseSecurityOptions
{
    public const string SectionName = "Database";

    public bool RequireRestrictedRuntimeRole { get; init; }
}

public sealed partial class RuntimeRoleGuard(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    IOptions<DatabaseSecurityOptions> options,
    ILogger<RuntimeRoleGuard> logger) : IHostedService
{
    private const int MaxAttempts = 4;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (environment.IsDevelopment() && !options.Value.RequireRestrictedRuntimeRole)
        {
            return;
        }

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                await VerifyCurrentRoleAsync(cancellationToken);
                return;
            }
            catch (DbException) when (attempt < MaxAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task VerifyCurrentRoleAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<GarageDbContext>();
        var roleInfo = await dbContext.Database
            .SqlQueryRaw<DatabaseRoleInfo>(
                "SELECT current_user AS role_name, rolsuper AS is_superuser, rolbypassrls AS bypass_rls " +
                "FROM pg_roles WHERE rolname = current_user")
            .SingleAsync(cancellationToken);

        if (roleInfo.IsSuperuser || roleInfo.BypassRls)
        {
            throw new InvalidOperationException(
                "API runtime database role must not have SUPERUSER or BYPASSRLS privileges.");
        }

        LogRuntimeRoleVerified(logger, roleInfo.RoleName);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Verified restricted PostgreSQL runtime role {RoleName}")]
    private static partial void LogRuntimeRoleVerified(ILogger logger, string roleName);

    private sealed record DatabaseRoleInfo(string RoleName, bool IsSuperuser, bool BypassRls);
}
