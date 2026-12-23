using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Infrastructure.Notifications.Messaging;

public sealed record MessagingCheckResult(string Step, bool Passed, string Detail);

/// <summary>
/// Proves that Garage can reach and sign in to Sankrav Messages, without publishing anything. It cannot prove that the
/// encryption key matches: only a real message does.
/// </summary>
public sealed class MessagingConnectionCheck(IOptions<MessagingOptions> options, ICustomerMessaging messaging)
{
    private static readonly TimeSpan BrokerTimeout = TimeSpan.FromSeconds(10);

    public async Task<IReadOnlyList<MessagingCheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        if (!messaging.IsEnabled)
        {
            return [new("Configuration", false, "Messaging:Enabled is false")];
        }

        try
        {
            _ = options.Value;
        }
        catch (OptionsValidationException ex)
        {
            return [.. ex.Failures.Select(failure => new MessagingCheckResult("Configuration", false, failure))];
        }

        return
        [
            new("Configuration", true, "complete"),
            await StepAsync("Templates", async () =>
                $"{(await messaging.GetTemplatesAsync(cancellationToken)).Count} published to Garage"),
            await StepAsync("Status", async () =>
                await messaging.GetStatusAsync(Guid.NewGuid(), cancellationToken) is null
                    ? "an unknown message is reported as unknown"
                    : throw new InvalidDataException()),
            await StepAsync("Broker", () => SignInAsync(cancellationToken)),
        ];
    }

    private static async Task<string> SignInAsync(CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(Environment.GetEnvironmentVariable(MessagingOptions.ConnectionVariable)!),
            AutomaticRecoveryEnabled = false,
            RequestedConnectionTimeout = BrokerTimeout,
        };
        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        return "signed in, nothing published";
    }

    // Exception text can hold addresses or credentials, so only the kinds of failure are shown.
    private static async Task<MessagingCheckResult> StepAsync(string step, Func<Task<string>> run)
    {
        try
        {
            return new(step, true, await run());
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidDataException
            || SankravMessaging.IsTransportFailure(ex))
        {
            var status = (ex as HttpRequestException)?.StatusCode is { } code ? $" {(int)code}" : "";
            var cause = ex.GetBaseException();
            return new(step, false, ex.GetType().Name + status + (cause == ex ? "" : $" / {cause.GetType().Name}"));
        }
    }
}
