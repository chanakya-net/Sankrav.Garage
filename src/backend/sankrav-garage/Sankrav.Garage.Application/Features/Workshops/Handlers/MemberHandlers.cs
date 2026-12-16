using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Workshops.Handlers;

public sealed record ListMembersQuery(Guid WorkshopId);

public sealed class ListMembersQueryHandler(IWorkshopPersistence persistence)
{
    public async Task<ErrorOr<IReadOnlyList<WorkshopMemberDto>>> Handle(
        ListMembersQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var members = await persistence.ListMembersAsync(query.WorkshopId, cancellationToken);
        return ErrorOrFactory.From(members);
    }
}

public sealed record ChangeMemberRoleCommand(Guid WorkshopId, Guid MemberId, WorkshopRole Role);

public sealed class ChangeMemberRoleCommandValidator : AbstractValidator<ChangeMemberRoleCommand>
{
    public ChangeMemberRoleCommandValidator()
    {
        RuleFor(x => x.WorkshopId).NotEmpty();
        RuleFor(x => x.MemberId).NotEmpty();
        RuleFor(x => x.Role).IsInEnum();
    }
}

public sealed class ChangeMemberRoleCommandHandler(
    IWorkshopPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public Task<ErrorOr<WorkshopMemberDto>> Handle(
        ChangeMemberRoleCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!currentStaff.IsAuthenticated)
        {
            return Task.FromResult<ErrorOr<WorkshopMemberDto>>(GarageErrors.Auth.Unauthorized);
        }

        return persistence.ChangeMemberRoleAsync(
            command.WorkshopId,
            currentStaff.StaffUserId,
            command.MemberId,
            command.Role,
            timeProvider.GetUtcNow(),
            cancellationToken);
    }
}

public sealed record RemoveMemberCommand(Guid WorkshopId, Guid MemberId);

public sealed class RemoveMemberCommandValidator : AbstractValidator<RemoveMemberCommand>
{
    public RemoveMemberCommandValidator()
    {
        RuleFor(x => x.WorkshopId).NotEmpty();
        RuleFor(x => x.MemberId).NotEmpty();
    }
}

public sealed class RemoveMemberCommandHandler(
    IWorkshopPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public Task<ErrorOr<Success>> Handle(
        RemoveMemberCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!currentStaff.IsAuthenticated)
        {
            return Task.FromResult<ErrorOr<Success>>(GarageErrors.Auth.Unauthorized);
        }

        return persistence.RemoveMemberAsync(
            command.WorkshopId,
            currentStaff.StaffUserId,
            command.MemberId,
            timeProvider.GetUtcNow(),
            cancellationToken);
    }
}
