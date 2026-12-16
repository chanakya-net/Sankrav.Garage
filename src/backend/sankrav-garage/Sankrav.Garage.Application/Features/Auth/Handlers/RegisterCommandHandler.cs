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

public sealed record RegisterCommand(
    string DisplayName,
    string Email,
    string? Phone = null)
{
    public override string ToString() => nameof(RegisterCommand);
}

public sealed class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    public RegisterCommandValidator()
    {
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(160);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
        RuleFor(x => x.Phone).MaximumLength(32).When(x => !string.IsNullOrWhiteSpace(x.Phone));
    }
}

public sealed class RegisterCommandHandler(
    IAuthPersistence authPersistence,
    IOpaqueTokenPrimitives tokens,
    IMessageBus messageBus,
    TimeProvider timeProvider)
{
    public const string AcceptedMessage =
        "If the email address can be registered, a verification code has been sent.";

    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);

    public async Task<ErrorOr<GenericAuthAcceptedResponse>> Handle(
        RegisterCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var normalizedEmail = StaffUser.NormalizeEmail(command.Email);
        var existing = await authPersistence.FindUserByEmailAsync(normalizedEmail, cancellationToken);

        if (existing is not null)
        {
            if (!existing.EmailVerified && existing.IsActive && !existing.IsCodeCooldownActive(now))
            {
                await DispatchReRegistrationCodeAsync(existing, command, now, cancellationToken);
            }

            return new GenericAuthAcceptedResponse(AcceptedMessage);
        }

        // Password is set only at email verification so neither first-mover nor last-mover can hijack an unverified email.
        var user = StaffUser.CreateWithEmail(
            command.DisplayName,
            command.Email,
            StaffUser.UnsetPasswordSentinel,
            emailVerified: false,
            now,
            command.Phone);

        var code = tokens.CreateNumericCode();
        var codeHash = tokens.HashVerificationCode(user.Id, VerificationPurpose.EmailVerification, code);
        var expiresAt = now.Add(CodeLifetime);
        var verification = AuthVerificationCode.Create(
            user.Id,
            VerificationPurpose.EmailVerification,
            codeHash,
            expiresAt,
            now,
            new PendingRegistrationProfile(command.DisplayName, command.Phone));

        var created = await authPersistence.RegisterUserWithCodeAsync(user, verification, cancellationToken);
        if (created && user.Email is not null)
        {
            await messageBus.PublishAsync(
                new DispatchVerificationEmailMessage(
                    new VerificationEmailMessage(user.Email, user.DisplayName, code, expiresAt)));
        }

        return new GenericAuthAcceptedResponse(AcceptedMessage);
    }

    private async Task DispatchReRegistrationCodeAsync(
        StaffUser existing,
        RegisterCommand command,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (existing.Email is null)
        {
            return;
        }

        var code = tokens.CreateNumericCode();
        var codeHash = tokens.HashVerificationCode(existing.Id, VerificationPurpose.EmailVerification, code);
        var expiresAt = now.Add(CodeLifetime);
        var verification = AuthVerificationCode.Create(
            existing.Id,
            VerificationPurpose.EmailVerification,
            codeHash,
            expiresAt,
            now,
            new PendingRegistrationProfile(command.DisplayName, command.Phone));

        var saved = await authPersistence.SaveVerificationCodeIfAllowedAsync(
            existing.Id,
            verification,
            now,
            cancellationToken);

        if (saved)
        {
            await messageBus.PublishAsync(
                new DispatchVerificationEmailMessage(
                    new VerificationEmailMessage(existing.Email, command.DisplayName.Trim(), code, expiresAt)));
        }
    }
}
