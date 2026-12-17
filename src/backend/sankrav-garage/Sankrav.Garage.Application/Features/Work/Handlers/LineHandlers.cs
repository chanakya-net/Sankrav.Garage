using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Money;

namespace Sankrav.Garage.Application.Features.Work.Handlers;

public sealed record GetJobWorkQuery(Guid JobId);

public sealed class GetJobWorkQueryHandler(IJobWorkPersistence persistence, ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<JobWorkDto>> Handle(GetJobWorkQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError ? scope.Errors : await persistence.GetWorkAsync(scope.Value, query.JobId, cancellationToken);
    }
}

/// <summary>A typed line. Quantity is text ("3.5") so it never passes through binary floating point.</summary>
public sealed record JobLineFields(
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    string Quantity,
    long? UnitPricePaise,
    Guid? FavouriteId);

public sealed record AddJobLineCommand(Guid JobId, int ExpectedRevision, JobLineFields Line) : IRevisionedJobCommand;

public sealed record UpdateJobLineCommand(Guid JobId, Guid LineId, int ExpectedRevision, JobLineFields Line)
    : IRevisionedJobCommand;

public sealed record RemoveJobLineCommand(Guid JobId, Guid LineId, int ExpectedRevision) : IRevisionedJobCommand;

public sealed class JobLineFieldsValidator : AbstractValidator<JobLineFields>
{
    public JobLineFieldsValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Description).NotEmpty().MaximumLength(JobLine.DescriptionMaxLength);
        RuleFor(x => x.ReasonNeeded).MaximumLength(JobLine.ReasonMaxLength);
        RuleFor(x => x.ImpactIfNotDone).MaximumLength(JobLine.ReasonMaxLength);
        RuleFor(x => x.Unit).NotEmpty().MaximumLength(JobLine.UnitMaxLength);
        RuleFor(x => x.Quantity).NotEmpty().MaximumLength(12);
        RuleFor(x => x.UnitPricePaise).InclusiveBetween(0, MoneyMath.MaxUnitPricePaise).When(x => x.UnitPricePaise.HasValue);
        RuleFor(x => x.FavouriteId).NotEqual(Guid.Empty).When(x => x.FavouriteId.HasValue);
    }
}

public sealed class AddJobLineCommandValidator : AbstractValidator<AddJobLineCommand>
{
    public AddJobLineCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.Line).NotNull().SetValidator(new JobLineFieldsValidator());
    }
}

public sealed class UpdateJobLineCommandValidator : AbstractValidator<UpdateJobLineCommand>
{
    public UpdateJobLineCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.Line).NotNull().SetValidator(new JobLineFieldsValidator());
    }
}

public sealed class RemoveJobLineCommandValidator : AbstractValidator<RemoveJobLineCommand>
{
    public RemoveJobLineCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
    }
}

public sealed class JobLineCommandHandler(
    IJobWorkPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public Task<ErrorOr<JobWorkDto>> Handle(AddJobLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return ChangeAsync(command.JobId, command.ExpectedRevision, LineOperation.Add, null, command.Line, cancellationToken);
    }

    public Task<ErrorOr<JobWorkDto>> Handle(UpdateJobLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return ChangeAsync(command.JobId, command.ExpectedRevision, LineOperation.Update, command.LineId, command.Line, cancellationToken);
    }

    public Task<ErrorOr<JobWorkDto>> Handle(RemoveJobLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return ChangeAsync(command.JobId, command.ExpectedRevision, LineOperation.Remove, command.LineId, null, cancellationToken);
    }

    private async Task<ErrorOr<JobWorkDto>> ChangeAsync(
        Guid jobId,
        int expectedRevision,
        LineOperation operation,
        Guid? lineId,
        JobLineFields? fields,
        CancellationToken cancellationToken)
    {
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        JobLineDraft? draft = null;
        if (fields is not null)
        {
            if (!MoneyMath.TryParseQuantity(fields.Quantity, out var quantity))
            {
                return GarageErrors.Line.InvalidQuantity;
            }

            draft = new JobLineDraft(
                fields.Kind,
                fields.Description,
                fields.ReasonNeeded,
                fields.ImpactIfNotDone,
                fields.Unit,
                quantity,
                fields.UnitPricePaise,
                fields.FavouriteId);
        }

        return await persistence.ChangeLineAsync(
            new LineChangeInput(scope.Value, jobId, expectedRevision, operation, lineId, draft, timeProvider.GetUtcNow()),
            cancellationToken);
    }
}

public sealed record RecordWorkEntryCommand(
    Guid JobId,
    Guid LineId,
    Guid EntryId,
    string Quantity,
    WorkEntryKind Kind,
    string? Reason,
    bool ConfirmDeclined);

public sealed class RecordWorkEntryCommandValidator : AbstractValidator<RecordWorkEntryCommand>
{
    public RecordWorkEntryCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.Quantity).NotEmpty().MaximumLength(12);
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Reason).MaximumLength(WorkEntry.ReasonMaxLength);
    }
}

/// <summary>Records what was used or done. Like notes, it needs no revision: the entry ID makes a retry safe.</summary>
public sealed class RecordWorkEntryCommandHandler(
    IJobWorkPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobWorkDto>> Handle(RecordWorkEntryCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        if (!MoneyMath.TryParseQuantity(command.Quantity, out var quantity))
        {
            return GarageErrors.Work.InvalidEntry;
        }

        var entry = new WorkEntryInput(command.EntryId, command.LineId, quantity, command.Kind, command.Reason);
        return await persistence.RecordWorkEntryAsync(
            new RecordWorkEntryInput(scope.Value, command.JobId, entry, command.ConfirmDeclined, timeProvider.GetUtcNow()),
            cancellationToken);
    }
}
