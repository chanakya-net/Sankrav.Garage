using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;

namespace Sankrav.Garage.Application.Features.Documents.Messages;

/// <summary>Chooses how an access code leaves: by WhatsApp when the customer can get it there, otherwise by email.</summary>
internal static class DocumentCodeDispatch
{
    public static object For(
        WorkshopScope scope, DocumentLinkCodeRecord record, DocumentAccessCodes codes, DateTimeOffset now)
    {
        var link = record.Link;
        var code = record.Document.HasShortAccessCode ? codes.ShortCode : codes.LongCode;
        var email = link.RecipientEmail is null
            ? null
            : new DocumentAccessCodeEmailMessage(
                link.RecipientEmail,
                record.WorkshopName,
                code.FormattedCode,
                link.EndsAt,
                record.WorkshopTimeZone,
                record.Document.Language);
        if (record.WhatsApp is not { } target)
        {
            return new DispatchDocumentAccessCodeEmailMessage(link.WorkshopId, link.Id, code.HmacHashHex, email!);
        }

        var message = DocumentMessageComposer.CodeMessage(target, code.FormattedCode, now);
        return new DispatchDocumentWhatsAppMessage(
            scope, link.Id, DocumentMessageComposer.Consent(target, message.TemplateKey), message)
        {
            AccessCodeHash = code.HmacHashHex,
            Fallback = email,
        };
    }

    /// <summary>Null when the link cannot go by WhatsApp. Only a new link has its token: a resend repeats the code alone.</summary>
    public static DispatchDocumentWhatsAppMessage? ForLink(
        WorkshopScope scope, DocumentLinkCodeRecord record, string token, DateTimeOffset now)
    {
        if (record.WhatsApp is not { } target
            || DocumentMessageComposer.LinkMessage(target, token, now) is not { } message)
        {
            return null;
        }

        return new DispatchDocumentWhatsAppMessage(
            scope, record.Link.Id, DocumentMessageComposer.Consent(target, message.TemplateKey), message);
    }
}
