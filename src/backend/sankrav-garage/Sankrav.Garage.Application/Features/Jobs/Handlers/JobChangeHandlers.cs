using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Jobs.Handlers;

public sealed record OpenJobCommand(
    Guid RequestKey,
    Guid CustomerId,
    Guid VehicleId,
    JobIntakeDto? Intake,
    DateOnly? ExpectedHandover,
    Guid? AssigneeMemberId);

public sealed class OpenJobCommandValidator : AbstractValidator<OpenJobCommand>
{
    public OpenJobCommandValidator()
    {
        RuleFor(x => x.RequestKey).NotEmpty();
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.Intake!).SetValidator(new JobIntakeDtoValidator()).When(x => x.Intake is not null);
        RuleFor(x => x.AssigneeMemberId).NotEqual(Guid.Empty).When(x => x.AssigneeMemberId.HasValue);
    }
}

public sealed class OpenJobCommandHandler(
    IJobPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<OpenJobResult>> Handle(OpenJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var intake = JobIntakeMapping.ToDetails(command.Intake);
        var fingerprint = RequestFingerprint.Compute(
            RequestKeyScopes.OpenJob,
            new { command.CustomerId, command.VehicleId, Intake = intake, command.ExpectedHandover, command.AssigneeMemberId });

        return await persistence.OpenJobAsync(
            new OpenJobInput(
                scope.Value,
                command.RequestKey,
                fingerprint,
                command.CustomerId,
                command.VehicleId,
                intake,
                command.ExpectedHandover,
                command.AssigneeMemberId,
                timeProvider.GetUtcNow()),
            cancellationToken);
    }
}

public sealed record ChangeJobIntakeCommand(
    Guid JobId,
    int ExpectedRevision,
    JobIntakeDto Intake,
    DateOnly? ExpectedHandover) : IRevisionedJobCommand;

public sealed class ChangeJobIntakeCommandValidator : AbstractValidator<ChangeJobIntakeCommand>
{
    public ChangeJobIntakeCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.Intake).NotNull().SetValidator(new JobIntakeDtoValidator());
    }
}

public sealed class ChangeJobIntakeCommandHandler(
    IJobPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobDetailDto>> Handle(ChangeJobIntakeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var now = timeProvider.GetUtcNow();
        var details = JobIntakeMapping.ToDetails(command.Intake);
        var actor = scope.Value.Actor;
        return await persistence.ChangeJobAsync(
            new JobRevisionedChange(
                scope.Value,
                command.JobId,
                command.ExpectedRevision,
                (job, intake) => job.ChangeIntake(command.ExpectedRevision, intake, details, command.ExpectedHandover, actor, now)),
            now,
            cancellationToken);
    }
}

public sealed record ChangeJobStatusCommand(
    Guid JobId,
    int ExpectedRevision,
    JobWorkStatus Status,
    JobDelayReason? DelayReason) : IRevisionedJobCommand;

public sealed class ChangeJobStatusCommandValidator : AbstractValidator<ChangeJobStatusCommand>
{
    public ChangeJobStatusCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.DelayReason).IsInEnum();
    }
}

public sealed class ChangeJobStatusCommandHandler(
    IJobPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobDetailDto>> Handle(ChangeJobStatusCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var now = timeProvider.GetUtcNow();
        var actor = scope.Value.Actor;
        return await persistence.ChangeJobAsync(
            new JobRevisionedChange(
                scope.Value,
                command.JobId,
                command.ExpectedRevision,
                (job, _) => job.ChangeStatus(command.ExpectedRevision, command.Status, command.DelayReason, actor, now)),
            now,
            cancellationToken);
    }
}

public sealed record AssignJobCommand(Guid JobId, int ExpectedRevision, Guid? MemberId) : IRevisionedJobCommand;

public sealed class AssignJobCommandValidator : AbstractValidator<AssignJobCommand>
{
    public AssignJobCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.MemberId).NotEqual(Guid.Empty).When(x => x.MemberId.HasValue);
    }
}

public sealed class AssignJobCommandHandler(
    IJobPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobDetailDto>> Handle(AssignJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var now = timeProvider.GetUtcNow();
        var actor = scope.Value.Actor;
        return await persistence.ChangeJobAsync(
            new JobRevisionedChange(
                scope.Value,
                command.JobId,
                command.ExpectedRevision,
                (job, _) => job.Assign(command.ExpectedRevision, command.MemberId, actor, now),
                command.MemberId),
            now,
            cancellationToken);
    }
}

public sealed record AddJobNoteCommand(Guid JobId, Guid NoteId, string Body);

public sealed class AddJobNoteCommandValidator : AbstractValidator<AddJobNoteCommand>
{
    public AddJobNoteCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.NoteId).NotEmpty();
        RuleFor(x => x.Body).NotEmpty().MaximumLength(JobNote.BodyMaxLength);
    }
}

public sealed class AddJobNoteCommandHandler(
    IJobPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobNoteDto>> Handle(AddJobNoteCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.AddNoteAsync(
            new AddJobNoteInput(scope.Value, command.JobId, command.NoteId, command.Body, timeProvider.GetUtcNow()),
            cancellationToken);
    }
}

public sealed class JobIntakeDtoValidator : AbstractValidator<JobIntakeDto>
{
    public JobIntakeDtoValidator()
    {
        RuleFor(x => x.OdometerKm).InclusiveBetween(0, JobIntakeDetails.MaxOdometerKm).When(x => x.OdometerKm.HasValue);
        RuleFor(x => x.FuelLevel).InclusiveBetween(0, JobIntakeDetails.MaxFuelLevel).When(x => x.FuelLevel.HasValue);
        RuleFor(x => x.RoughEstimatePaise)
            .InclusiveBetween(0L, Domain.Money.MoneyMath.MaxUnitPricePaise)
            .When(x => x.RoughEstimatePaise.HasValue);
        RuleFor(x => x.Complaint).MaximumLength(JobIntakeDetails.TextMaxLength);
        RuleFor(x => x.RequestedWork).MaximumLength(JobIntakeDetails.TextMaxLength);
        RuleFor(x => x.Belongings).MaximumLength(JobIntakeDetails.TextMaxLength);
        RuleFor(x => x.ExistingDamage).MaximumLength(JobIntakeDetails.TextMaxLength);
    }
}

public static class JobIntakeMapping
{
    public static JobIntakeDetails ToDetails(JobIntakeDto? dto) =>
        dto is null
            ? JobIntakeDetails.Empty
            : new JobIntakeDetails(
                dto.OdometerKm,
                dto.FuelLevel,
                dto.Complaint,
                dto.RequestedWork,
                dto.Belongings,
                dto.ExistingDamage,
                dto.RoughEstimatePaise);

    public static JobIntakeDto ToDto(JobIntakeDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new JobIntakeDto(
            details.OdometerKm,
            details.FuelLevel,
            details.Complaint,
            details.RequestedWork,
            details.Belongings,
            details.ExistingDamage,
            details.RoughEstimatePaise);
    }
}
