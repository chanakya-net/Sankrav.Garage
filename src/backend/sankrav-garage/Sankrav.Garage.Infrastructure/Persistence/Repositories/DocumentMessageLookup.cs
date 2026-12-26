using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Documents.Messages;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Whether the code of a share link can go to the customer by WhatsApp. Only for an intake receipt: the approved
/// wording names the vehicle intake. Runs inside the caller's workshop transaction.
/// </summary>
internal sealed class DocumentMessageLookup(
    GarageDbContext dbContext,
    ICustomerMessaging messaging,
    IMessageTemplateCatalog templates)
{
    /// <param name="version">The shared document.</param>
    /// <param name="email">The address staff chose. Another person's address means the customer must not get the code.</param>
    /// <param name="isCustomersEmail">True when the address is known to be the customer's.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    public async Task<DocumentMessageTarget?> FindAsync(
        DocumentVersion version,
        string? email,
        bool isCustomersEmail,
        CancellationToken cancellationToken)
    {
        if (!messaging.IsEnabled || version.Kind != DocumentKind.Intake)
        {
            return null;
        }

        var facts = await (
            from job in dbContext.Jobs.AsNoTracking()
            join customer in dbContext.Customers.AsNoTracking()
                on new { job.WorkshopId, Id = job.CustomerId } equals new { customer.WorkshopId, customer.Id }
            join workshop in dbContext.Workshops.AsNoTracking() on job.WorkshopId equals workshop.Id
            where job.WorkshopId == version.WorkshopId && job.Id == version.JobId
            select new
            {
                customer.Phone,
                customer.Email,
                customer.MessagesAllowed,
                customer.MessagesAnswerId,
                customer.MessagesAnsweredAt,
                customer.MessagesNotice,
                Message = new DocumentMessageFacts(workshop.Name, workshop.Phone, job.RegistrationAtIntake),
            }).SingleAsync(cancellationToken);

        var chosen = ContactNormalization.NormalizeOptionalEmail(email);
        var isForCustomer = isCustomersEmail || chosen is null
            || chosen == ContactNormalization.NormalizeOptionalEmail(facts.Email);
        if (!isForCustomer
            || facts is not { MessagesAllowed: true, MessagesAnswerId: { } answerId, MessagesAnsweredAt: { } answeredAt }
            || ContactNormalization.IndianMobile(facts.Phone) is not { } phone)
        {
            return null;
        }

        var published = await templates.ListAsync(cancellationToken);
        return DocumentMessageComposer.FindCodeTemplate(published) is not { } codeTemplate
            ? null
            : new DocumentMessageTarget(phone, version.JobId, codeTemplate)
            {
                ConsentAnswerId = answerId,
                ConsentAnsweredAt = answeredAt,
                ConsentNotice = facts.MessagesNotice,
                Link = DocumentMessageComposer.ComposeLink(published, facts.Message),
            };
    }
}
