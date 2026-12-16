using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Auth.Handlers;

public sealed record SignInCommand(string Email, string Password, Guid? WorkshopId = null)
{
    public override string ToString() => nameof(SignInCommand);
}

public sealed class SignInCommandValidator : AbstractValidator<SignInCommand>
{
    public SignInCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
    }
}

public sealed class SignInCommandHandler(
    IAuthPersistence authPersistence,
    IPasswordHashing passwordHashing,
    IOpaqueTokenPrimitives tokens,
    IAccessTokenIssuer tokenIssuer,
    TimeProvider timeProvider)
{
    private const string DummyBcryptHash = "$2a$12$R9h/cIPz0gi.URNNX3kh2OPST9/PgBkqquzi.Ss7KIUgO2t0jWMUW";
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(14);

    public async Task<ErrorOr<AuthSessionResponse>> Handle(
        SignInCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var user = await authPersistence.FindUserByEmailAsync(
            StaffUser.NormalizeEmail(command.Email),
            cancellationToken);

        if (user is null || string.Equals(user.PasswordHash, StaffUser.UnsetPasswordSentinel, StringComparison.Ordinal))
        {
            _ = passwordHashing.Verify(command.Password, DummyBcryptHash);
            return GarageErrors.Auth.InvalidCredentials;
        }

        if (!passwordHashing.Verify(command.Password, user.PasswordHash))
        {
            return GarageErrors.Auth.InvalidCredentials;
        }

        if (!user.IsActive)
        {
            return GarageErrors.Auth.AccountInactive;
        }

        if (!user.EmailVerified)
        {
            return GarageErrors.Auth.EmailNotVerified;
        }

        var refreshToken = tokens.CreateToken();
        var issued = await authPersistence.CreateSignInSessionAsync(
            new SignInPersistenceInput(
                user.Id,
                command.WorkshopId,
                refreshToken.Hash,
                now.Add(RefreshLifetime),
                now),
            cancellationToken);

        if (issued.IsError)
        {
            return issued.Errors;
        }

        return AuthResponseFactory.Create(issued.Value, refreshToken.Plaintext, tokenIssuer, now);
    }
}
