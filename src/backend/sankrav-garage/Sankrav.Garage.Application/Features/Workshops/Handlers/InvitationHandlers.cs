using ErrorOr;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Workshops.Handlers;

public sealed record InviteStaffCommand(Guid WorkshopId, string Email, WorkshopRole Role)
{
    public override string ToString() => nameof(InviteStaffCommand);
}

public sealed class InviteStaffCommandValidator : AbstractValidator<InviteStaffCommand>
{
    public InviteStaffCommandValidator()
    {
        RuleFor(x => x.WorkshopId).NotEmpty();
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
        RuleFor(x => x.Role).IsInEnum();
    }
}

public sealed class InviteStaffCommandHandler(
    IWorkshopPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    public async Task<ErrorOr<StaffInvitationDto>> Handle(
        InviteStaffCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!currentStaff.IsAuthenticated)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        var now = timeProvider.GetUtcNow();
        var expiresAt = now.Add(InvitationLifetime);

        var created = await persistence.CreateInvitationAsync(
            new CreateInvitationPersistenceInput(
                command.WorkshopId,
                currentStaff.StaffUserId,
                command.Email.Trim(),
                command.Role,
                expiresAt,
                now),
            cancellationToken);

        if (created.IsError)
        {
            return created.Errors;
        }

        var inv = created.Value.Invitation;
        return new StaffInvitationDto(
            inv.Id,
            inv.WorkshopId,
            inv.MaskedEmail,
            inv.Role,
            inv.ExpiresAt,
            inv.AcceptedAt,
            inv.RevokedAt,
            inv.CreatedAt,
            inv.MaskedEmail,
            inv.DeliveryState);
    }

}

public sealed record ListInvitationsQuery(Guid WorkshopId);

public sealed class ListInvitationsQueryHandler(IWorkshopPersistence persistence)
{
    public async Task<ErrorOr<IReadOnlyList<StaffInvitationDto>>> Handle(
        ListInvitationsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var invitations = await persistence.ListInvitationsAsync(query.WorkshopId, cancellationToken);
        return ErrorOrFactory.From(invitations);
    }
}

public sealed record WithdrawInvitationCommand(Guid WorkshopId, Guid InvitationId);

public sealed class WithdrawInvitationCommandHandler(IWorkshopPersistence persistence, ICurrentStaffContext currentStaff)
{
    public Task<ErrorOr<Success>> Handle(WithdrawInvitationCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        return persistence.WithdrawAsync(command.WorkshopId, command.InvitationId, currentStaff.StaffUserId, ct);
    }
}
