using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Messages.Contracts;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Messages.Abstractions;

public sealed record RequestJobMessageInput(
    WorkshopScope Scope,
    Guid JobId,
    Guid MessageId,
    JobMessageKind Kind,
    string RecipientKey,
    DateTimeOffset Now);

public sealed record StopJobMessageInput(WorkshopScope Scope, Guid JobId, Guid MessageId, DateTimeOffset Now);

public interface IJobMessagePersistence
{
    Task<ErrorOr<JobMessagesDto>> GetAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Saves the message with its history entry. A background worker sends it after the commit.</summary>
    Task<ErrorOr<JobMessagesDto>> RequestAsync(RequestJobMessageInput input, CancellationToken cancellationToken);

    /// <summary>Stops a message that has not left yet. Stopping it again changes nothing.</summary>
    Task<ErrorOr<JobMessagesDto>> StopAsync(StopJobMessageInput input, CancellationToken cancellationToken);
}
