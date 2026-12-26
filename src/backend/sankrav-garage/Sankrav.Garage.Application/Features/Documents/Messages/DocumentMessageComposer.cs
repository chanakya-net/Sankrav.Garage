using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Messages;

namespace Sankrav.Garage.Application.Features.Documents.Messages;

/// <summary>
/// The customer's own WhatsApp number, their saved consent and what the messages may say. It exists only when the
/// access code can go by WhatsApp.
/// </summary>
public sealed record DocumentMessageTarget(string PhoneNumber, Guid JobId, MessageTemplate CodeTemplate)
{
    public required Guid ConsentAnswerId { get; init; }

    public required DateTimeOffset ConsentAnsweredAt { get; init; }

    public string? ConsentNotice { get; init; }

    /// <summary>Null when the link itself cannot go by WhatsApp. Staff then share it as before.</summary>
    public DocumentLinkMessageContent? Link { get; init; }

    public override string ToString() => nameof(DocumentMessageTarget);
}

public sealed record DocumentLinkMessageContent(MessageTemplate Template, IReadOnlyList<MessageField> Body)
{
    public override string ToString() => nameof(DocumentLinkMessageContent);
}

public sealed record DocumentMessageFacts(string WorkshopName, string WorkshopPhone, string Registration)
{
    public override string ToString() => nameof(DocumentMessageFacts);
}

/// <summary>Builds the two messages of an intake receipt: its access code, and the button that opens it.</summary>
public static class DocumentMessageComposer
{
    public const string CodeTemplateKey = "garage_intake_form";
    public const string LinkTemplateKey = "garage_document_ready";

    private const int CodeLength = 6;
    private const string Locale = "en-US";
    private const string DocumentName = "intake receipt";

    /// <summary>
    /// Completes "This is your OTP code for …" when the template leaves that part to Garage. Meta limits the length without
    /// publishing the limit. It refused "opening your service intake document" and accepts this text.
    /// </summary>
    private const string CodePurpose = "Vehicle intake";

    /// <summary>"d/" and the 32-byte token in Base64Url.</summary>
    private const int LinkPathLength = 45;

    /// <summary>Messages refuses a code that is valid for longer than 90 minutes after the request.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// The first value is the code. A template without a fixed purpose has a second one, and Messages refuses the message
    /// when it is missing or when it is sent although the template does not have it.
    /// </summary>
    public static MessageTemplate? FindCodeTemplate(IReadOnlyList<MessageTemplate> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        var template = Newest(templates, CodeTemplateKey, "AUTHENTICATION");
        if (template is not { Named: false, Header.Count: 0, Buttons.Count: 0 })
        {
            return null;
        }

        return template.Body switch
        {
            [{ Name: "1", Type: "Text", Limit: >= CodeLength }] => template,
            [{ Name: "1", Type: "Text", Limit: >= CodeLength }, { Name: "2", Type: "Text" } purpose]
                when purpose.Limit >= CodePurpose.Length => template,
            _ => null,
        };
    }

    public static DocumentLinkMessageContent? ComposeLink(IReadOnlyList<MessageTemplate> templates, DocumentMessageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(facts);
        var template = Newest(templates, LinkTemplateKey, "UTILITY");
        if (template is not { Named: true, Header.Count: 0, Body.Count: 4, Buttons: [{ Type: "URL", Limit: >= LinkPathLength }] })
        {
            return null;
        }

        var body = new List<MessageField>(template.Body.Count);
        foreach (var field in template.Body)
        {
            var value = ValueOf(field.Name, facts)?.Trim();
            if (field.Type != "Text" || string.IsNullOrEmpty(value) || value.Length > field.Limit
                || !JobMessageComposer.IsAllowed(value))
            {
                return null;
            }

            body.Add(new MessageField(field.Name, value));
        }

        return new DocumentLinkMessageContent(template, body);
    }

    public static CustomerConsent Consent(DocumentMessageTarget target, string templateKey)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new CustomerConsent(Reference(target.ConsentAnswerId), templateKey, target.PhoneNumber, target.ConsentAnsweredAt)
        {
            Notice = target.ConsentNotice,
        };
    }

    public static CustomerMessage CodeMessage(DocumentMessageTarget target, string code, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);
        var field = new MessageField("1", code);
        return Message(target, target.CodeTemplate, now) with
        {
            Body = target.CodeTemplate.Body.Count == 1 ? [field] : [field, new MessageField("2", CodePurpose)],
        };
    }

    /// <summary>The template holds the site's address, so the button value is only the path after it.</summary>
    public static CustomerMessage? LinkMessage(DocumentMessageTarget target, string token, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);
        var path = $"d/{token}";
        return target.Link is { } link && path.Length <= link.Template.Buttons[0].Limit
            ? Message(target, link.Template, now) with
            {
                Body = link.Body,
                Buttons = [new MessageButton(link.Template.Buttons[0].Index, "URL", path)],
            }
            : null;
    }

    private static CustomerMessage Message(DocumentMessageTarget target, MessageTemplate template, DateTimeOffset now) =>
        new()
        {
            MessageId = Guid.NewGuid(),
            PhoneNumber = target.PhoneNumber,
            ConsentReference = Reference(target.ConsentAnswerId),
            TransactionReference = Reference(target.JobId),
            TemplateKey = template.Key,
            Locale = template.Locale,
            Revision = template.Number,
            Category = template.Category,
            RequestedAt = now,
            ExpiresAt = now + Lifetime,
        };

    private static MessageTemplate? Newest(IReadOnlyList<MessageTemplate> templates, string key, string category) =>
        templates
            .Where(t => t.Key == key && t.Category == category && t is { Locale: Locale, Variant: "Text" })
            .MaxBy(t => t.Number);

    private static string? ValueOf(string field, DocumentMessageFacts facts) =>
        field switch
        {
            "workshop" => facts.WorkshopName,
            "document" => DocumentName,
            "vehicle" => facts.Registration,
            "phone" => facts.WorkshopPhone,
            _ => null,
        };

    private static string Reference(Guid id) => id.ToString("N");
}
