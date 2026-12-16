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

public sealed record RegisterCommand(
    string DisplayName,
    string Email,
    string Password,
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
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
        RuleFor(x => x.Phone).MaximumLength(32).When(x => !string.IsNullOrWhiteSpace(x.Phone));
    }
}

public sealed partial class RegisterCommandHandler(
    IAuthPersistence authPersistence,
    IPasswordHashing passwordHashing,
    IOpaqueTokenPrimitives tokens,
    IAuthEmailSender emailSender,
    TimeProvider timeProvider,
    ILogger<RegisterCommandHandler> logger)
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
            if (!existing.EmailVerified && existing.IsActive)
            {
                await IssueAndSendCodeAsync(existing, now, cancellationToken);
            }

            return new GenericAuthAcceptedResponse(AcceptedMessage);
        }

        var passwordHash = passwordHashing.Hash(command.Password);
        var user = StaffUser.CreateWithEmail(
            command.DisplayName,
            command.Email,
            passwordHash,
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
            now);

        var created = await authPersistence.RegisterUserWithCodeAsync(user, verification, cancellationToken);
        if (created)
        {
            await TrySendVerificationEmailAsync(user, code, expiresAt, cancellationToken);
        }

        return new GenericAuthAcceptedResponse(AcceptedMessage);
    }

    private async Task IssueAndSendCodeAsync(StaffUser user, DateTimeOffset now, CancellationToken cancellationToken)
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
        await TrySendVerificationEmailAsync(user, code, expiresAt, cancellationToken);
    }

    private async Task TrySendVerificationEmailAsync(
        StaffUser user,
        string code,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        if (user.Email is null)
        {
            return;
        }

        try
        {
            await emailSender.SendEmailVerificationAsync(
                new VerificationEmailMessage(user.Email, user.DisplayName, code, expiresAt),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogVerificationEmailFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Verification email delivery failed with {FailureType}; account retained for retry.")]
    private static partial void LogVerificationEmailFailed(ILogger logger, string failureType);
}
