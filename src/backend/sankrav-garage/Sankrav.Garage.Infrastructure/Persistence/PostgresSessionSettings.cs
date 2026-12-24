using Microsoft.EntityFrameworkCore;

namespace Sankrav.Garage.Infrastructure.Persistence;

public static class PostgresSessionSettings
{
    public const string WorkshopIdSetting = "app.workshop_id";
    public const string StaffUserIdSetting = "app.staff_user_id";

    public const string SessionRefreshHashSetting = "app.session_refresh_hash";
    public const string SessionFamilyIdSetting = "app.session_family_id";
    public const string DocumentLinkTokenHashSetting = "app.document_link_token_hash";
    public const string DocumentCleanupCutoffSetting = "app.document_cleanup_cutoff";
    public const string ApprovalTokenHashSetting = "app.approval_token_hash";
    public const string ApprovalExpiryCutoffSetting = "app.approval_expiry_cutoff";
    public const string ApprovalEmailStaleCutoffSetting = "app.approval_email_stale_cutoff";

    /// <summary>Lets a registration see and replace this installation's earlier binding in any workshop.</summary>
    public const string PushInstallationIdSetting = "app.push_installation_id";

    /// <summary>Lets a registration see and replace another binding holding the same FCM token, in any workshop.</summary>
    public const string PushTokenHashSetting = "app.push_token_hash";

    /// <summary>Lets the push dispatcher list which workshops have alerts to plan or pushes due, across workshops.</summary>
    public const string PushDispatchCutoffSetting = "app.push_dispatch_cutoff";

    /// <summary>Lets the message dispatcher list which workshops have customer messages due, across workshops.</summary>
    public const string MessageDispatchCutoffSetting = "app.message_dispatch_cutoff";

    public static async Task SetLocalConfigAsync(
        this DbContext dbContext,
        string settingName,
        string value,
        CancellationToken cancellationToken)
    {
        EnsureOpenTransaction(dbContext);
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT set_config({settingName}, {value}, true)",
            cancellationToken);
    }

    public static async Task SetLocalConfigsAsync(
        this DbContext dbContext,
        IReadOnlyList<(string Name, string Value)> settings,
        CancellationToken cancellationToken)
    {
        EnsureOpenTransaction(dbContext);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Count == 0)
        {
            return;
        }

        var names = new string[settings.Count];
        var values = new string[settings.Count];
        for (var i = 0; i < settings.Count; i++)
        {
            names[i] = settings[i].Name;
            values[i] = settings[i].Value;
        }

        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT set_config(s.name, s.value, true) FROM unnest({names}, {values}) AS s(name, value)",
            cancellationToken);
    }

    public static void EnsureOpenTransaction(DbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Transaction-local PostgreSQL session settings require an active explicit transaction.");
        }
    }
}
