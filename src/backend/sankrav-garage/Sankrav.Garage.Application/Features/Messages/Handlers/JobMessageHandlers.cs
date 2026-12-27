using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Messages.Abstractions;
using Sankrav.Garage.Application.Features.Messages.Contracts;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Messages.Handlers;

public sealed record GetJobMessagesQuery(Guid JobId);

public sealed class GetJobMessagesQueryHandler(IJobMessagePersistence persistence, ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<JobMessagesDto>> Handle(GetJobMessagesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.GetAsync(scope.Value, query.JobId, cancellationToken);
    }
}

/// <summary>
/// Staff pressed the button. The server chooses the recipient, the template and its values. RecipientKey only proves
/// which number staff saw.
/// </summary>
public sealed record RequestJobMessageCommand(Guid JobId, Guid MessageId, JobMessageKind Kind, string RecipientKey);

public sealed class RequestJobMessageCommandValidator : AbstractValidator<RequestJobMessageCommand>
{
    public RequestJobMessageCommandValidator()
    {
        RuleFor(x => x.MessageId).NotEmpty();
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.RecipientKey).NotEmpty().MaximumLength(64);
    }
}

public sealed class RequestJobMessageCommandHandler(
    IJobMessagePersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobMessagesDto>> Handle(RequestJobMessageCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var input = new RequestJobMessageInput(
            scope.Value, command.JobId, command.MessageId, command.Kind, command.RecipientKey, timeProvider.GetUtcNow());
        return await persistence.RequestAsync(input, cancellationToken);
    }
}

/// <summary>Staff pressed "Don't send" while a message about a delay or a cancellation was still waiting.</summary>
public sealed record StopJobMessageCommand(Guid JobId, Guid MessageId);

public sealed class StopJobMessageCommandHandler(
    IJobMessagePersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobMessagesDto>> Handle(StopJobMessageCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.StopAsync(
                new StopJobMessageInput(scope.Value, command.JobId, command.MessageId, timeProvider.GetUtcNow()),
                cancellationToken);
    }
}
