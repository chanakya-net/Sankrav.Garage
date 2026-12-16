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

public sealed partial class InviteStaffCommandHandler(
    IWorkshopPersistence persistence,
    ICurrentStaffContext currentStaff,
    IOpaqueTokenPrimitives tokens,
    IAuthEmailSender emailSender,
    TimeProvider timeProvider,
    ILogger<InviteStaffCommandHandler> logger)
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
        var token = tokens.CreateToken();
        var expiresAt = now.Add(InvitationLifetime);

        var created = await persistence.CreateInvitationAsync(
            new CreateInvitationPersistenceInput(
                command.WorkshopId,
                currentStaff.StaffUserId,
                command.Email.Trim(),
                command.Role,
                token.Hash,
                expiresAt,
                now),
            cancellationToken);

        if (created.IsError)
        {
            return created.Errors;
        }

        await TrySendInviteEmailAsync(created.Value, token.Plaintext, cancellationToken);

        var inv = created.Value.Invitation;
        return new StaffInvitationDto(
            inv.Id,
            inv.WorkshopId,
            inv.Email,
            inv.Role,
            inv.ExpiresAt,
            inv.AcceptedAt,
            inv.RevokedAt,
            inv.CreatedAt);
    }

    private async Task TrySendInviteEmailAsync(
        CreatedInvitationResult created,
        string plaintextToken,
        CancellationToken cancellationToken)
    {
        try
        {
            await emailSender.SendStaffInvitationAsync(
                new StaffInvitationEmailMessage(
                    created.Invitation.Email,
                    created.WorkshopName,
                    created.InvitedByName,
                    created.Invitation.Role,
                    plaintextToken,
                    created.Invitation.ExpiresAt),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogInviteEmailFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Staff invitation email delivery failed with {FailureType}.")]
    private static partial void LogInviteEmailFailed(ILogger logger, string failureType);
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

public sealed record AcceptInvitationCommand(
    string Token,
    string? DisplayName = null,
    string? Password = null)
{
    public override string ToString() => nameof(AcceptInvitationCommand);
}

public sealed class AcceptInvitationCommandValidator : AbstractValidator<AcceptInvitationCommand>
{
    public AcceptInvitationCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(256);
        RuleFor(x => x.DisplayName).MaximumLength(160).When(x => !string.IsNullOrWhiteSpace(x.DisplayName));
        RuleFor(x => x.Password).MinimumLength(8).MaximumLength(128).When(x => !string.IsNullOrWhiteSpace(x.Password));
    }
}

public sealed class AcceptInvitationCommandHandler(
    IWorkshopPersistence persistence,
    ICurrentStaffContext currentStaff,
    IPasswordHashing passwordHashing,
    IOpaqueTokenPrimitives tokens,
    IAccessTokenIssuer tokenIssuer,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(14);

    public async Task<ErrorOr<AuthSessionResponse>> Handle(
        AcceptInvitationCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var tokenHash = tokens.HashToken(command.Token.Trim());
        var refreshToken = tokens.CreateToken();
        var passwordHash = string.IsNullOrWhiteSpace(command.Password)
            ? null
            : passwordHashing.Hash(command.Password);

        var accepted = await persistence.AcceptInvitationAsync(
            new AcceptInvitationPersistenceInput(
                tokenHash,
                currentStaff.IsAuthenticated ? currentStaff.StaffUserId : null,
                string.IsNullOrWhiteSpace(command.DisplayName) ? null : command.DisplayName.Trim(),
                passwordHash,
                refreshToken.Hash,
                now.Add(RefreshLifetime),
                now),
            cancellationToken);

        if (accepted.IsError)
        {
            return accepted.Errors;
        }

        return AuthResponseFactory.Create(accepted.Value, refreshToken.Plaintext, tokenIssuer, now);
    }
}
