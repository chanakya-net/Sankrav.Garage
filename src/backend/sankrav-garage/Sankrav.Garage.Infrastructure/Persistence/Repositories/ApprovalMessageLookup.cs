using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Approvals.Messages;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Whether an estimate can go to the customer by WhatsApp. Runs inside the caller's workshop transaction.</summary>
public sealed partial class ApprovalMessageLookup(
    GarageDbContext dbContext,
    ICustomerMessaging messaging,
    IMessageTemplateCatalog templates,
    ILogger<ApprovalMessageLookup> logger)
{
    private const string Savepoint = "message_templates";

    public async Task<bool> CanReachAsync(Job job, Customer customer, CancellationToken cancellationToken) =>
        await FindAsync(job, customer, cancellationToken) is not null;

    public async Task<ApprovalMessageTarget?> FindAsync(Job job, Customer customer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(customer);
        if (!messaging.IsEnabled
            || customer is not { MessagesAllowed: true, MessagesAnswerId: { } answerId, MessagesAnsweredAt: { } answeredAt }
            || ContactNormalization.IndianMobile(customer.Phone) is not { } phone)
        {
            return null;
        }

        var workshop = await dbContext.Workshops.AsNoTracking()
            .Where(w => w.Id == job.WorkshopId)
            .Select(w => new { w.Name, w.Phone })
            .SingleAsync(cancellationToken);
        var published = await ListTemplatesAsync(cancellationToken);
        return ApprovalMessageComposer.Compose(published, workshop.Name, workshop.Phone, job.RegistrationAtIntake) is { } content
            ? new ApprovalMessageTarget(phone, job.Id, content.Template, content.Body)
            {
                ConsentAnswerId = answerId,
                ConsentAnsweredAt = answeredAt,
                ConsentNotice = customer.MessagesNotice,
            }
            : null;
    }

    /// <summary>Unreadable templates mean no WhatsApp. They never undo the staff's change in the same transaction.</summary>
    internal async Task<IReadOnlyList<MessageTemplate>> ListTemplatesAsync(CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("The templates are read in the caller's transaction.");
        await transaction.CreateSavepointAsync(Savepoint, cancellationToken);
        try
        {
            var published = await templates.ListAsync(cancellationToken);
            await transaction.ReleaseSavepointAsync(Savepoint, cancellationToken);
            return [.. published.Where(IsWhole)];
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogTemplatesFailed(logger, ex.GetType().Name);
            await transaction.RollbackToSavepointAsync(Savepoint, cancellationToken);
            return [];
        }
    }

    /// <summary>The saved copy is JSON, so it can hold gaps that the type does not allow.</summary>
    private static bool IsWhole(MessageTemplate? template) =>
        template is { Header: not null, Body: not null, Buttons: not null }
        && template.Header.All(f => f is not null) && template.Body.All(f => f is not null) && template.Buttons.All(b => b is not null);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The message templates were not read ({ExceptionType}).")]
    private static partial void LogTemplatesFailed(ILogger logger, string exceptionType);
}
