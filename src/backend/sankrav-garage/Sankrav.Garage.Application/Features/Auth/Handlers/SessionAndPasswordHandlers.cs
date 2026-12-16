using ErrorOr;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Auth.Handlers;

public sealed record RefreshSessionCommand(string RefreshToken, Guid? WorkshopId = null)
{
    public override string ToString() => nameof(RefreshSessionCommand);
}

public sealed class RefreshSessionCommandValidator : AbstractValidator<RefreshSessionCommand>
{
    public RefreshSessionCommandValidator() =>
        RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(256);
}

public sealed class RefreshSessionCommandHandler(
    IAuthPersistence authPersistence,
    IOpaqueTokenPrimitives tokens,
    IAccessTokenIssuer tokenIssuer,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(14);

    public async Task<ErrorOr<AuthSessionResponse>> Handle(
        RefreshSessionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var presentedHash = tokens.HashToken(command.RefreshToken.Trim());
        var successor = tokens.CreateToken();

        var rotated = await authPersistence.RotateSessionAsync(
            new RotateSessionPersistenceInput(
                presentedHash,
                command.WorkshopId,
                successor.Hash,
                now.Add(RefreshLifetime),
                now),
            cancellationToken);

        if (rotated.IsError)
        {
            return rotated.Errors;
        }

        return AuthResponseFactory.Create(rotated.Value, successor.Plaintext, tokenIssuer, now);
    }
}

public sealed record SignOutCommand(string? RefreshToken = null)
{
    public override string ToString() => nameof(SignOutCommand);
}

public sealed class SignOutCommandHandler(
    IAuthPersistence authPersistence,
    IOpaqueTokenPrimitives tokens,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<Success>> Handle(SignOutCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var refreshHash = string.IsNullOrWhiteSpace(command.RefreshToken)
            ? null
            : tokens.HashToken(command.RefreshToken.Trim());

        var sessionId = currentStaff.IsAuthenticated ? currentStaff.SessionId : (Guid?)null;
        var staffUserId = currentStaff.IsAuthenticated ? currentStaff.StaffUserId : (Guid?)null;

        if (refreshHash is null && sessionId is null)
        {
            return Result.Success;
        }

        await authPersistence.RevokeSessionAsync(
            refreshHash,
            sessionId,
            staffUserId,
            "signed-out",
            now,
            cancellationToken);

        return Result.Success;
    }
}

public sealed record RequestPasswordResetCommand(string Email)
{
    public override string ToString() => nameof(RequestPasswordResetCommand);
}

public sealed class RequestPasswordResetCommandValidator : AbstractValidator<RequestPasswordResetCommand>
{
    public RequestPasswordResetCommandValidator() =>
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
}

public sealed partial class RequestPasswordResetCommandHandler(
    IAuthPersistence authPersistence,
    IPasswordHashing passwordHashing,
    IOpaqueTokenPrimitives tokens,
    IAuthEmailSender emailSender,
    TimeProvider timeProvider,
    ILogger<RequestPasswordResetCommandHandler> logger)
{
    public const string AcceptedMessage =
        "If an account exists for that email address, a password reset code has been sent.";

    private const string DummyBcryptHash = "$2a$12$R9h/cIPz0gi.URNNX3kh2OPST9/PgBkqquzi.Ss7KIUgO2t0jWMUW";
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);

    public async Task<ErrorOr<GenericAuthAcceptedResponse>> Handle(
        RequestPasswordResetCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var user = await authPersistence.FindUserByEmailAsync(
            StaffUser.NormalizeEmail(command.Email),
            cancellationToken);

        if (user is { IsActive: true, Email: not null })
        {
            var code = tokens.CreateNumericCode();
            var codeHash = tokens.HashVerificationCode(user.Id, VerificationPurpose.PasswordReset, code);
            var expiresAt = now.Add(CodeLifetime);
            var verification = AuthVerificationCode.Create(
                user.Id,
                VerificationPurpose.PasswordReset,
                codeHash,
                expiresAt,
                now);

            await authPersistence.SaveVerificationCodeAsync(verification, cancellationToken);
            try
            {
                await emailSender.SendPasswordResetAsync(
                    new PasswordResetEmailMessage(user.Email, user.DisplayName, code, expiresAt),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogPasswordResetEmailFailed(logger, ex.GetType().Name);
            }
        }
        else
        {
            // Equalize CPU work on unknown accounts to reduce email-enumeration timing signals.
            _ = passwordHashing.Verify(command.Email, DummyBcryptHash);
        }

        return new GenericAuthAcceptedResponse(AcceptedMessage);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Password reset email delivery failed with {FailureType}.")]
    private static partial void LogPasswordResetEmailFailed(ILogger logger, string failureType);
}

public sealed record ConfirmPasswordResetCommand(string Email, string Code, string NewPassword)
{
    public override string ToString() => nameof(ConfirmPasswordResetCommand);
}

public sealed class ConfirmPasswordResetCommandValidator : AbstractValidator<ConfirmPasswordResetCommand>
{
    public ConfirmPasswordResetCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
        RuleFor(x => x.Code).NotEmpty().Length(6).Matches("^[0-9]{6}$");
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(8).MaximumLength(128);
    }
}

public sealed class ConfirmPasswordResetCommandHandler(
    IAuthPersistence authPersistence,
    IPasswordHashing passwordHashing,
    TimeProvider timeProvider)
{
    public Task<ErrorOr<Success>> Handle(
        ConfirmPasswordResetCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var newHash = passwordHashing.Hash(command.NewPassword);
        return authPersistence.ConfirmPasswordResetAsync(
            new ConfirmPasswordResetPersistenceInput(
                StaffUser.NormalizeEmail(command.Email),
                command.Code.Trim(),
                newHash,
                now),
            cancellationToken);
    }
}

public sealed record GetCurrentStaffQuery;

public sealed class GetCurrentStaffQueryHandler(
    IAuthPersistence authPersistence,
    ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<CurrentStaffResponse>> Handle(
        GetCurrentStaffQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!currentStaff.IsAuthenticated)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        var user = await authPersistence.FindUserByIdAsync(currentStaff.StaffUserId, cancellationToken);
        if (user is null)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        var workshops = await authPersistence.GetActiveWorkshopsAsync(user.Id, cancellationToken);
        var active = currentStaff.WorkshopId.HasValue
            ? workshops.FirstOrDefault(w => w.WorkshopId == currentStaff.WorkshopId.Value)
            : null;

        var userDto = new StaffUserDto(user.Id, user.DisplayName, user.Email, user.Phone, user.EmailVerified);
        return new CurrentStaffResponse(userDto, active, workshops);
    }
}
