using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Messages;
using Sankrav.Garage.Application.Features.Messages.Abstractions;
using Sankrav.Garage.Application.Features.Messages.Contracts;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Customer messages of a job. Lock order: jobs (FOR NO KEY UPDATE) → insert job_messages → job_events. The job lock
/// makes two people pressing the button at once wait for each other, so only the first message is saved.
/// </summary>
public sealed class JobMessagePersistence(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    ICustomerMessaging messaging,
    IMessageTemplateCatalog templates) : IJobMessagePersistence
{
    /// <summary>What a message would hold now, or why it cannot be sent.</summary>
    private sealed record Draft(JobMessageBlock? Blocked, string? Phone, JobMessageContent? Content)
    {
        public JobMessageConsent? Consent { get; init; }
    }

    public async Task<ErrorOr<JobMessagesDto>> GetAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await dbContext.Jobs.AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        var dto = await BuildAsync(job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    public async Task<ErrorOr<JobMessagesDto>> RequestAsync(
        RequestJobMessageInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == scope.WorkshopId && j.Id == input.JobId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        var saved = await dbContext.JobMessages.AsNoTracking()
            .SingleOrDefaultAsync(m => m.WorkshopId == scope.WorkshopId && m.Id == input.MessageId, cancellationToken);
        if (saved is not null)
        {
            // A replay is the same request for the same number. Anything else needs an ID of its own.
            return saved.JobId == job.Id && saved.Kind == input.Kind
                && input.RecipientKey == RecipientKey(job, saved.RecipientPhone)
                ? await BuildAsync(job, cancellationToken)
                : GarageErrors.Message.IdTaken;
        }

        var draft = await DraftAsync(job, input.Kind, cancellationToken);
        if (draft.Blocked is { } blocked)
        {
            return GarageErrors.Message.For(blocked);
        }

        // The customer was edited after staff opened the screen: never send to a number they did not see.
        if (input.RecipientKey != RecipientKey(job, draft.Phone!))
        {
            return GarageErrors.Message.RecipientChanged;
        }

        Add(input, job, draft);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PersistenceFailures.IsUniqueViolation(ex))
        {
            // The same ID saved at the same moment for another job: the job lock only orders requests of one job.
            return GarageErrors.Message.IdTaken;
        }

        var dto = await BuildAsync(job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    private void Add(RequestJobMessageInput input, Job job, Draft draft)
    {
        var scope = input.Scope;
        dbContext.JobMessages.Add(JobMessage.Create(
            new JobMessageInput(
                input.MessageId, scope.WorkshopId, job.Id, input.Kind, draft.Phone!, draft.Content!, scope.MemberId)
            {
                Consent = draft.Consent!,
            },
            input.Now));
        dbContext.JobEvents.Add(JobEvent.Record(
            job,
            JobEventKind.CustomerMessageRequested,
            [new JobFieldChange("message", null, input.Kind.ToString())],
            scope.MemberId,
            input.Now));
    }

    private static string RecipientKey(Job job, string phone) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{job.CustomerId:N}{phone}")))[..16];

    private async Task<Draft> DraftAsync(Job job, JobMessageKind kind, CancellationToken cancellationToken)
    {
        // The customer's number as it is now, so a corrected number works for a job already open.
        var customer = await dbContext.Customers.AsNoTracking()
            .Where(c => c.WorkshopId == job.WorkshopId && c.Id == job.CustomerId)
            .Select(c => new { c.Phone, c.MessagesAllowed, c.MessagesAnswerId, c.MessagesAnsweredAt, c.MessagesNotice })
            .SingleAsync(cancellationToken);
        var phone = ContactNormalization.IndianMobile(customer.Phone);
        if (!messaging.IsEnabled)
        {
            return new Draft(JobMessageBlock.Off, phone, null);
        }

        if (job.IsWorkLocked)
        {
            return new Draft(JobMessageBlock.JobClosed, phone, null);
        }

        if (phone is null)
        {
            return new Draft(JobMessageBlock.PhoneNotIndian, null, null);
        }

        var alreadySent = await dbContext.JobMessages.AsNoTracking().AnyAsync(
            m => m.WorkshopId == job.WorkshopId && m.JobId == job.Id && m.Kind == kind && m.RecipientPhone == phone
                && m.Status != JobMessageStatus.Failed,
            cancellationToken);
        if (alreadySent)
        {
            return new Draft(JobMessageBlock.AlreadySent, phone, null);
        }

        if (customer is not { MessagesAllowed: true, MessagesAnswerId: { } answerId, MessagesAnsweredAt: { } answeredAt })
        {
            var block = customer.MessagesAllowed == false ? JobMessageBlock.ConsentDeclined : JobMessageBlock.ConsentMissing;
            return new Draft(block, phone, null);
        }

        var workshop = await dbContext.Workshops.AsNoTracking()
            .Where(w => w.Id == job.WorkshopId)
            .Select(w => new { w.Name, w.Phone })
            .SingleAsync(cancellationToken);
        var content = JobMessageComposer.Compose(
            kind,
            await templates.ListAsync(cancellationToken),
            new JobMessageFacts(workshop.Name, workshop.Phone, job.RegistrationAtIntake, job.JobNumber));
        return new Draft(content is null ? JobMessageBlock.TemplateUnavailable : null, phone, content)
        {
            Consent = new JobMessageConsent(answerId, answeredAt, customer.MessagesNotice),
        };
    }

    private async Task<JobMessagesDto> BuildAsync(Job job, CancellationToken cancellationToken)
    {
        var draft = await DraftAsync(job, JobMessageKind.JobReceived, cancellationToken);
        var messages = await (
            from message in dbContext.JobMessages.AsNoTracking()
            join member in dbContext.WorkshopMembers.AsNoTracking()
                on new { message.WorkshopId, Id = message.RequestedBy } equals new { member.WorkshopId, member.Id }
            join user in dbContext.StaffUsers.AsNoTracking() on member.StaffUserId equals user.Id
            where message.WorkshopId == job.WorkshopId && message.JobId == job.Id
            orderby message.RequestedAt descending
            select new JobMessageDto(
                message.Id,
                message.Kind,
                message.Status,
                message.Outcome,
                message.RecipientPhone,
                user.DisplayName,
                message.RequestedAt,
                message.UpdatedAt))
            .ToListAsync(cancellationToken);
        return new JobMessagesDto(
            messaging.IsEnabled,
            draft.Phone,
            draft.Phone is null ? null : RecipientKey(job, draft.Phone),
            [new JobMessageOptionDto(JobMessageKind.JobReceived, draft.Blocked)],
            messages);
    }
}
