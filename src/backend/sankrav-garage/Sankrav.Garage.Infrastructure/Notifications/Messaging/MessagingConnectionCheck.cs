using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Approvals.Messages;
using Sankrav.Garage.Application.Features.Documents.Messages;
using Sankrav.Garage.Application.Features.Messages;
using Sankrav.Garage.Domain.Enums;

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
            .. await TemplatesAsync(cancellationToken),
            await StepAsync("Status", async () =>
                await messaging.GetStatusAsync(Guid.NewGuid(), cancellationToken) is null
                    ? "an unknown message is reported as unknown"
                    : throw new InvalidDataException()),
            await StepAsync("Broker", () => SignInAsync(cancellationToken)),
        ];
    }

    internal async Task<IReadOnlyList<MessagingCheckResult>> TemplatesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<MessageTemplate> templates = [];
        var downloaded = await StepAsync("Templates", async () =>
        {
            templates = await messaging.GetTemplatesAsync(cancellationToken);
            return $"{templates.Count} published to Garage";
        });
        return downloaded.Passed ? [downloaded, .. CheckTemplates(templates, options.Value)] : [downloaded];
    }

    /// <summary>Fills each template with sample values, because one that does not fit is silently not used.</summary>
    private static IEnumerable<MessagingCheckResult> CheckTemplates(
        IReadOnlyList<MessageTemplate> templates, MessagingOptions settings)
    {
        const string sample = "Sample 1";
        var link = DocumentMessageComposer.ComposeLink(templates, new DocumentMessageFacts(sample, sample, sample));
        var estimate = ApprovalMessageComposer.Compose(templates, sample, sample, sample);
        var facts = new JobMessageFacts(sample, sample, sample, sample) { ReadyDate = new DateOnly(2030, 9, 30) };
        var names = new MessageTemplateNames(settings.TemplateNames);
        MessagingCheckResult Result(string name, bool fits, string detail) =>
            new($"Template {names.ToPublished(name)}", fits, fits ? detail : Problem(templates, name));

        yield return Result(
            DocumentMessageComposer.CodeTemplateKey, DocumentMessageComposer.FindCodeTemplate(templates) is not null, "ready");
        yield return Result(
            DocumentMessageComposer.LinkTemplateKey, link is not null, $"ready, its button opens {link?.Template.Buttons[0].Prefix}");
        yield return Result(
            ApprovalMessageComposer.TemplateKey,
            estimate is not null,
            $"ready, its button opens {estimate?.Template.Buttons[0].Prefix}");
        foreach (var kind in Enum.GetValues<JobMessageKind>())
        {
            var job = JobMessageComposer.Compose(kind, templates, facts);
            yield return Result(JobMessageComposer.TemplateOf(kind), job is not null, "ready");
        }
    }

    /// <summary>A missing template is put right in Messages, one with other fields in Garage. Only field names are shown.</summary>
    private static string Problem(IReadOnlyList<MessageTemplate> templates, string name)
    {
        var found = templates.Where(t => t.Key == name).Select(t =>
            $"{t.Locale} {t.Category} v{t.Number}, body: {string.Join(", ", t.Body.Select(f => f.Name))}, buttons: {t.Buttons.Count}");
        return string.Join("; ", found) is { Length: > 0 } published
            ? $"published, but Garage cannot fill it ({published})"
            : "not published to Garage";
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
