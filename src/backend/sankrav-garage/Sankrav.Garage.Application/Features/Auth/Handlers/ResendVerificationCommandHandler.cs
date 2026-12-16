using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Auth.Messages;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Auth.Handlers;

public sealed record ResendVerificationCommand(string Email)
{
    public override string ToString() => nameof(ResendVerificationCommand);
}

public sealed class ResendVerificationCommandValidator : AbstractValidator<ResendVerificationCommand>
{
    public ResendVerificationCommandValidator() =>
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
}

public sealed class ResendVerificationCommandHandler(
    IAuthPersistence authPersistence,
    IOpaqueTokenPrimitives tokens,
    IMessageBus messageBus,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);

    public async Task<ErrorOr<GenericAuthAcceptedResponse>> Handle(
        ResendVerificationCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var user = await authPersistence.FindUserByEmailAsync(
            StaffUser.NormalizeEmail(command.Email),
            cancellationToken);

        if (user is { EmailVerified: false, IsActive: true, Email: not null }
            && !user.IsCodeCooldownActive(now))
        {
            var code = tokens.CreateNumericCode();
            var codeHash = tokens.HashVerificationCode(user.Id, VerificationPurpose.EmailVerification, code);
            var expiresAt = now.Add(CodeLifetime);
            var verification = AuthVerificationCode.Create(
                user.Id,
                VerificationPurpose.EmailVerification,
                codeHash,
                expiresAt,
                now);

            var saved = await authPersistence.SaveVerificationCodeIfAllowedAsync(
                user.Id,
                verification,
                now,
                cancellationToken);

            if (saved)
            {
                await messageBus.PublishAsync(
                    new DispatchVerificationEmailMessage(
                        new VerificationEmailMessage(user.Email, user.DisplayName, code, expiresAt)));
            }
        }

        return new GenericAuthAcceptedResponse(RegisterCommandHandler.AcceptedMessage);
    }
}
