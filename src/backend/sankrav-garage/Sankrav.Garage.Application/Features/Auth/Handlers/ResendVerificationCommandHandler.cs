using ErrorOr;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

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

public sealed partial class ResendVerificationCommandHandler(
    IAuthPersistence authPersistence,
    IOpaqueTokenPrimitives tokens,
    IAuthEmailSender emailSender,
    TimeProvider timeProvider,
    ILogger<ResendVerificationCommandHandler> logger)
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

        if (user is { EmailVerified: false, IsActive: true, Email: not null })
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

            await authPersistence.SaveVerificationCodeAsync(verification, cancellationToken);
            try
            {
                await emailSender.SendEmailVerificationAsync(
                    new VerificationEmailMessage(user.Email, user.DisplayName, code, expiresAt),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogResendEmailFailed(logger, ex.GetType().Name);
            }
        }

        return new GenericAuthAcceptedResponse(RegisterCommandHandler.AcceptedMessage);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Verification code resend failed with {FailureType}.")]
    private static partial void LogResendEmailFailed(ILogger logger, string failureType);
}
