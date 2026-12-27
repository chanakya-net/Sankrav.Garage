using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Messages.Abstractions;
using Sankrav.Garage.Application.Features.Messages.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Customer messages of a job. Lock order: jobs (FOR NO KEY UPDATE) → insert job_messages → job_events. The job lock
/// makes two people sending the same message at once wait for each other, so only the first message is saved.
/// </summary>
public sealed class JobMessagePersistence(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    ICustomerMessaging messaging,
    JobMessageTriggers triggers,
    TimeProvider timeProvider) : IJobMessagePersistence
{
    private const int PhoneKeyLength = 16;

    private static readonly JobMessageKind[] LaterKinds =
        [JobMessageKind.JobDelayed, JobMessageKind.VehicleReady, JobMessageKind.JobCancelled];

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
        var job = await LockJobAsync(scope, input.JobId, cancellationToken);
        if (job is null)
        {
            return GarageErrors.Job.NotFound;
        }

        var saved = await dbContext.JobMessages.AsNoTracking()
            .SingleOrDefaultAsync(m => m.WorkshopId == scope.WorkshopId && m.Id == input.MessageId, cancellationToken);
        if (saved is not null)
        {
            // A replay is the same request for the same number. Anything else needs an ID of its own.
            return saved.JobId == job.Id && saved.Kind == input.Kind
                && SeenPhone(input.RecipientKey) == PhoneKey(job, saved.RecipientPhone)
                ? await BuildAsync(job, cancellationToken)
                : GarageErrors.Message.IdTaken;
        }

        var draft = await triggers.DraftAsync(job, input.Kind, input.Now, cancellationToken);
        if (draft.Blocked is { } blocked)
        {
            return GarageErrors.Message.For(blocked);
        }

        // The customer was edited after staff opened the screen: never send to a number they did not see.
        // A delay tells a day, so it must also be the choice of that day they saw, not a later one of the same day.
        var seen = input.Kind == JobMessageKind.JobDelayed ? input.RecipientKey : SeenPhone(input.RecipientKey);
        if (seen != RecipientKey(job, draft.Phone!, draft.HandoverChosenAt))
        {
            return GarageErrors.Message.RecipientChanged;
        }

        triggers.Add(
            job,
            new JobMessageInput(
                input.MessageId, scope.WorkshopId, job.Id, input.Kind, draft.Phone!, draft.Content!, scope.MemberId)
            {
                Consent = draft.Consent!,
                HandoverDate = draft.HandoverDate,
            },
            input.Now);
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

    public async Task<ErrorOr<JobMessagesDto>> StopAsync(StopJobMessageInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var job = await LockJobAsync(scope, input.JobId, cancellationToken);
        if (job is null)
        {
            return GarageErrors.Job.NotFound;
        }

        // Waits for a claim that is being saved, so the message is either stopped or on its way, never both.
        var message = await dbContext.JobMessages
            .Where(m => m.WorkshopId == scope.WorkshopId && m.Id == input.MessageId && m.JobId == job.Id)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        if (message is null)
        {
            return GarageErrors.Message.NotFound;
        }

        var canBeStopped = message.Kind is JobMessageKind.JobDelayed or JobMessageKind.JobCancelled;
        if (!message.IsStoppedByStaff && !(canBeStopped && message.Stop(JobMessage.StoppedByStaff, input.Now)))
        {
            return GarageErrors.Message.TooLateToStop;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        var dto = await BuildAsync(job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return dto;
    }

    private async Task<Job?> LockJobAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken)
    {
        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        return job is not null && JobQueries.CanSee(scope, job) ? job : null;
    }

    /// <summary>What staff saw: the customer's number and, after it, when the later day they can tell was chosen.</summary>
    private static string RecipientKey(Job job, string phone, DateTimeOffset? handoverChosenAt) =>
        PhoneKey(job, phone) + handoverChosenAt?.UtcTicks.ToString("X", CultureInfo.InvariantCulture);

    private static string PhoneKey(Job job, string phone) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{job.CustomerId:N}{phone}")))[..PhoneKeyLength];

    private static string SeenPhone(string key) => key.Length > PhoneKeyLength ? key[..PhoneKeyLength] : key;

    private async Task<JobMessagesDto> BuildAsync(Job job, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var draft = await triggers.DraftAsync(job, JobMessageKind.JobReceived, now, cancellationToken);
        var options = new List<JobMessageOptionDto> { new(JobMessageKind.JobReceived, draft.Blocked) };
        DateTimeOffset? handoverChosenAt = null;
        foreach (var kind in LaterKinds)
        {
            // Offered only once the job is at that point.
            var later = await triggers.DraftAsync(job, kind, now, cancellationToken);
            handoverChosenAt ??= later.HandoverChosenAt;
            if (later.Blocked is not (JobMessageBlock.NotNeeded or JobMessageBlock.Off))
            {
                options.Add(new JobMessageOptionDto(kind, later.Blocked));
            }
        }

        var messages = await (
            from message in dbContext.JobMessages.AsNoTracking()
            join member in dbContext.WorkshopMembers.AsNoTracking()
                on new { message.WorkshopId, Id = message.RequestedBy } equals new { member.WorkshopId, member.Id }
            join user in dbContext.StaffUsers.AsNoTracking() on member.StaffUserId equals user.Id
            where message.WorkshopId == job.WorkshopId && message.JobId == job.Id

                // Replaced by a later change before it left: the customer never got it.
                && (message.Outcome == null || message.Outcome != JobMessage.Replaced)
            orderby message.RequestedAt descending
            select new JobMessageDto(
                message.Id,
                message.Kind,
                message.Status == JobMessageStatus.Failed && message.Outcome == JobMessage.StoppedByStaff
                    ? JobMessageStatus.Stopped
                    : message.Status,
                message.Outcome,
                message.RecipientPhone,
                user.DisplayName,
                message.RequestedAt,
                message.UpdatedAt,
                message.Status == JobMessageStatus.Waiting && message.Attempts == message.HeldBack
                    && (message.Kind == JobMessageKind.JobDelayed || message.Kind == JobMessageKind.JobCancelled)
                        ? message.NextActionAt
                        : null))
            .ToListAsync(cancellationToken);
        return new JobMessagesDto(
            messaging.IsEnabled,
            draft.Phone,
            draft.Phone is null ? null : RecipientKey(job, draft.Phone, handoverChosenAt),
            options,
            messages);
    }
}
