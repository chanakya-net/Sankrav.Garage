using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Notifications;

namespace Sankrav.Garage.Application.Features.Auth.Messages;

public sealed record DispatchVerificationEmailMessage(VerificationEmailMessage Message)
{
    public override string ToString() => nameof(DispatchVerificationEmailMessage);
}

public sealed record DispatchPasswordResetEmailMessage(PasswordResetEmailMessage Message)
{
    public override string ToString() => nameof(DispatchPasswordResetEmailMessage);
}

public sealed partial class AuthEmailDispatchHandler(
    IAuthEmailSender emailSender,
    ILogger<AuthEmailDispatchHandler> logger)
{
    public async Task Handle(DispatchVerificationEmailMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            await emailSender.SendEmailVerificationAsync(command.Message, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogVerificationEmailFailed(logger, ex.GetType().Name);
        }
    }

    public async Task Handle(DispatchPasswordResetEmailMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            await emailSender.SendPasswordResetAsync(command.Message, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPasswordResetEmailFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Verification email delivery failed with {FailureType}; account retained for retry.")]
    private static partial void LogVerificationEmailFailed(ILogger logger, string failureType);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Password reset email delivery failed with {FailureType}.")]
    private static partial void LogPasswordResetEmailFailed(ILogger logger, string failureType);
}
