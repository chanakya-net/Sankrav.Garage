using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Notifications.Push;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

/// <summary>Stands in for FCM: records every push it is handed and answers with scripted outcomes (default Sent).</summary>
public sealed class RecordingPushSender : IPushSender
{
    private readonly ConcurrentQueue<PushSendOutcome> _script = new();

    public ConcurrentQueue<PushMessage> Attempts { get; } = new();

    public bool IsEnabled => true;

    /// <summary>Runs inside every send, before the answer: lets a test change the database mid-send.</summary>
    public Func<PushMessage, Task>? DuringSend { get; set; }

    public void AnswerNext(params PushSendOutcome[] outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        foreach (var outcome in outcomes)
        {
            _script.Enqueue(outcome);
        }
    }

    public async Task<PushSendOutcome> SendAsync(PushMessage message, CancellationToken cancellationToken)
    {
        Attempts.Enqueue(message);
        if (DuringSend is { } hook)
        {
            await hook(message);
        }

        return _script.TryDequeue(out var scripted) ? scripted : PushSendOutcome.Sent;
    }
}

/// <summary>The phone's push calls, the dispatcher, and direct reads of the push tables (as the migrator).</summary>
internal static class PushCalls
{
    public static Task<HttpResponseMessage> RegisterAsync(
        HttpClient client,
        Guid workshopId,
        Guid installationId,
        Guid bindingId,
        string token,
        string platform = "Android") =>
        client.PostAsJsonAsync(
            "/api/devices/push-token",
            new RegisterPushTokenRequest(token, platform, installationId, workshopId, bindingId),
            GarageApiFactory.JsonOptions);

    public static async Task<(Guid Installation, Guid Binding)> RegisterPhoneAsync(WorkshopActor actor, string token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var installation = Guid.NewGuid();
        var binding = Guid.NewGuid();
        var response = await RegisterAsync(actor.Client, actor.Workshop.Id, installation, binding, token);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return (installation, binding);
    }

    public static async Task<HttpResponseMessage> UnregisterAsync(HttpClient client, Guid installationId, Guid bindingId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/devices/push-token");
        request.Content = JsonContent.Create(
            new UnregisterPushTokenRequest(installationId, bindingId),
            options: GarageApiFactory.JsonOptions);
        return await client.SendAsync(request);
    }

    public static Task<int> DispatchAsync(GarageApiFactory factory) =>
        factory.Services.GetRequiredService<PushDispatcher>().RunOnceAsync(TestContext.Current.CancellationToken);

    public static Task<long> BindingCountAsync(ClonedGarageDatabase db, string where) =>
        ApprovalSql.CountAsync(db, $"SELECT count(*) FROM device_push_tokens WHERE {where}");

    public static async Task<string?> DeliveryStatusAsync(ClonedGarageDatabase db, Guid alertId, Guid bindingId)
    {
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            $"SELECT status FROM push_deliveries WHERE alert_id = '{alertId}' AND binding_id = '{bindingId}'",
            migrator);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    /// <summary>A committed alert for the member on the job, as the approval paths write it (push pending).</summary>
    public static async Task<Guid> InsertAlertAsync(ClonedGarageDatabase db, Guid workshopId, Guid jobId, Guid memberId)
    {
        var id = Guid.NewGuid();
        await ApprovalSql.ExecAsync(db, AlertInsertSql(id, workshopId, jobId, memberId));
        return id;
    }

    public static string AlertInsertSql(Guid id, Guid workshopId, Guid jobId, Guid memberId) =>
        "INSERT INTO staff_alerts (id, workshop_id, job_id, member_id, kind, created_at, push_pending) " +
        $"VALUES ('{id}', '{workshopId}', '{jobId}', '{memberId}', 'ApprovalAnswered', now() - interval '5 seconds', true);";

    public static async Task<string?> DeliveryOutcomeAsync(ClonedGarageDatabase db, Guid alertId, Guid bindingId)
    {
        await using var migrator = new NpgsqlConnection(db.MigratorConnectionString);
        await migrator.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            $"SELECT outcome FROM push_deliveries WHERE alert_id = '{alertId}' AND binding_id = '{bindingId}'",
            migrator);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    public static List<PushMessage> AttemptsFor(GarageApiFactory factory, Guid alertId) =>
        factory.PushSender.Attempts.Where(m => m.AlertId == alertId).ToList();
}

/// <summary>Row-level security checks for the push tables, as the restricted runtime role.</summary>
internal static class PushRls
{
    public static async Task AssertFailClosedAsync(NpgsqlConnection runtime)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        foreach (var table in new[] { "device_push_tokens", "push_deliveries", "staff_alerts" })
        {
            Assert.Equal(0L, await ScalarAsync(runtime, tx, $"SELECT count(*) FROM {table}"));
        }

        await tx.RollbackAsync();
    }

    public static async Task AssertOtherWorkshopHiddenAsync(NpgsqlConnection runtime, Guid workshopA, Guid workshopB, Guid memberB)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        await ExecAsync(runtime, tx, $"SELECT set_config('app.workshop_id', '{workshopA}', true)");
        await ExecAsync(runtime, tx, $"SELECT set_config('app.push_dispatch_cutoff', '{DateTimeOffset.UtcNow.AddDays(1):O}', true)");
        Assert.Equal(1L, await ScalarAsync(runtime, tx, "SELECT count(*) FROM device_push_tokens"));
        foreach (var table in new[] { "device_push_tokens", "push_deliveries", "staff_alerts" })
        {
            Assert.Equal(0L, await ScalarAsync(runtime, tx, $"SELECT count(*) FROM {table} WHERE workshop_id = '{workshopB}'"));
            var update = $"UPDATE {table} SET workshop_id = workshop_id WHERE workshop_id = '{workshopB}'";
            Assert.Equal(0, await ExecAsync(runtime, tx, update));
            Assert.Equal(0, await ExecAsync(runtime, tx, $"DELETE FROM {table} WHERE workshop_id = '{workshopB}'"));
        }

        var insert = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(
            runtime,
            tx,
            "INSERT INTO device_push_tokens (binding_id, workshop_id, member_id, staff_user_id, session_family_id, " +
            "installation_id, token, token_hash, platform, created_at, updated_at) VALUES " +
            $"('{Guid.NewGuid()}', '{workshopB}', '{memberB}', '{Guid.NewGuid()}', '{Guid.NewGuid()}', '{Guid.NewGuid()}', " +
            "'stolen', '\\x01', 'Android', now(), now())"));
        Assert.Equal("42501", insert.SqlState);
        await tx.RollbackAsync();
    }

    /// <summary>
    /// The dispatcher's scan policy: with no workshop and a cutoff it lists pending work across workshops, read only.
    /// </summary>
    public static async Task AssertDispatchScanIsReadOnlyAsync(NpgsqlConnection runtime, Guid workshopB)
    {
        await using var tx = await runtime.BeginTransactionAsync();
        await ExecAsync(runtime, tx, "SELECT set_config('app.workshop_id', '', true)");
        await ExecAsync(runtime, tx, $"SELECT set_config('app.push_dispatch_cutoff', '{DateTimeOffset.UtcNow.AddDays(1):O}', true)");
        var pending = $"SELECT count(*) FROM staff_alerts WHERE workshop_id = '{workshopB}' AND push_pending";
        Assert.Equal(1L, await ScalarAsync(runtime, tx, pending));
        Assert.Equal(0L, await ScalarAsync(runtime, tx, "SELECT count(*) FROM device_push_tokens"));
        Assert.Equal(0, await ExecAsync(runtime, tx, $"UPDATE staff_alerts SET push_pending = false WHERE workshop_id = '{workshopB}'"));
        Assert.Equal(0, await ExecAsync(runtime, tx, $"DELETE FROM push_deliveries WHERE workshop_id = '{workshopB}'"));
        await tx.RollbackAsync();
    }

    private static async Task<long> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection, tx);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<int> ExecAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection, tx);
        return await cmd.ExecuteNonQueryAsync();
    }
}
