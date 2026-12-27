using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Messages;

namespace Sankrav.Garage.Application.Features.Approvals.Messages;

/// <summary>
/// The customer's own WhatsApp number, their saved consent and the filled-in message, without the private link. It
/// exists only when an estimate can go by WhatsApp.
/// </summary>
public sealed record ApprovalMessageTarget(
    string PhoneNumber,
    Guid JobId,
    MessageTemplate Template,
    IReadOnlyList<MessageField> Body)
{
    public required Guid ConsentAnswerId { get; init; }

    public required DateTimeOffset ConsentAnsweredAt { get; init; }

    public string? ConsentNotice { get; init; }

    public override string ToString() => nameof(ApprovalMessageTarget);
}

/// <summary>Builds the message that an estimate is ready, with the button that opens it.</summary>
public static class ApprovalMessageComposer
{
    public const string TemplateKey = "garage_estimate_ready";

    /// <summary>"a/" and the 32-byte token in Base64Url.</summary>
    private const int LinkPathLength = 45;

    /// <summary>
    /// The email goes out only after this, so the customer never gets both. It ends before a link that is still on its
    /// way counts as failed.
    /// </summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    /// <summary>Null when no published template fits.</summary>
    public static (MessageTemplate Template, IReadOnlyList<MessageField> Body)? Compose(
        IReadOnlyList<MessageTemplate> templates,
        string workshopName,
        string workshopPhone,
        string registration)
    {
        var template = TemplateFields.Newest(templates, TemplateKey);
        if (template is not { Named: true, Header.Count: 0, Body.Count: 3, Buttons: [{ Type: "URL", Limit: >= LinkPathLength } button] }
            || PathBeforeToken(button) is null)
        {
            return null;
        }

        var names = template.Body.Select(f => f.Name).ToArray();
        var body = TemplateFields.Fill(template, names, field => field switch
        {
            TemplateFields.Workshop => workshopName,
            "phone" => workshopPhone,
            "vehicle" => registration,
            _ => null,
        });
        return body is null ? null : (template, body);
    }

    public static CustomerConsent Consent(ApprovalMessageTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new CustomerConsent(
            target.ConsentAnswerId.ToString("N"), target.Template.Key, target.PhoneNumber, target.ConsentAnsweredAt)
        {
            Notice = target.ConsentNotice,
        };
    }

    /// <summary>
    /// The template holds the start of the address: the site alone, or with the approval page's path. Null for any other
    /// address, which would open nothing.
    /// </summary>
    private static string? PathBeforeToken(MessageTemplateButton button) =>
        Uri.TryCreate(button.Prefix, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps
            && address.UserInfo.Length == 0 && button.Prefix.StartsWith(address.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal)
            ? button.Prefix[address.GetLeftPart(UriPartial.Authority).Length..] switch
            {
                "/" => "a/",
                "/a/" => string.Empty,
                _ => null,
            }
            : null;

    /// <summary>The button value is what the template's address lacks.</summary>
    public static CustomerMessage Message(ApprovalMessageTarget target, string token, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);
        var button = target.Template.Buttons[0];
        return new CustomerMessage
        {
            MessageId = Guid.NewGuid(),
            PhoneNumber = target.PhoneNumber,
            ConsentReference = target.ConsentAnswerId.ToString("N"),
            TransactionReference = target.JobId.ToString("N"),
            TemplateKey = target.Template.Key,
            Locale = target.Template.Locale,
            Revision = target.Template.Number,
            Category = target.Template.Category,
            RequestedAt = now,
            ExpiresAt = now + Lifetime,
            Body = target.Body,
            Buttons = [new MessageButton(button.Index, "URL", PathBeforeToken(button) + token)],
        };
    }
}
