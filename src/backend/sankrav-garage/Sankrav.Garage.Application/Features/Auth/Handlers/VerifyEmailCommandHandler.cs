using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Application.Features.Auth.Handlers;

public sealed record VerifyEmailCommand(string Email, string Code, string Password)
{
    public override string ToString() => nameof(VerifyEmailCommand);
}

public sealed class VerifyEmailCommandValidator : AbstractValidator<VerifyEmailCommand>
{
    public VerifyEmailCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
        RuleFor(x => x.Code).NotEmpty().Length(6).Matches("^[0-9]{6}$");
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
    }
}

public sealed class VerifyEmailCommandHandler(
    IAuthPersistence authPersistence,
    IPasswordHashing passwordHashing,
    IOpaqueTokenPrimitives tokens,
    IAccessTokenIssuer tokenIssuer,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(14);

    public async Task<ErrorOr<AuthSessionResponse>> Handle(
        VerifyEmailCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var passwordHash = passwordHashing.Hash(command.Password);
        var refreshToken = tokens.CreateToken();
        var result = await authPersistence.VerifyEmailAndCreateSessionAsync(
            new VerifyEmailPersistenceInput(
                StaffUser.NormalizeEmail(command.Email),
                command.Code.Trim(),
                passwordHash,
                refreshToken.Hash,
                now.Add(RefreshLifetime),
                now),
            cancellationToken);

        if (result.IsError)
        {
            return result.Errors;
        }

        return AuthResponseFactory.Create(result.Value, refreshToken.Plaintext, tokenIssuer, now);
    }
}

internal static class AuthResponseFactory
{
    public static AuthSessionResponse Create(
        SessionIssueResult issued,
        string refreshPlaintext,
        IAccessTokenIssuer tokenIssuer,
        DateTimeOffset now)
    {
        var access = tokenIssuer.Issue(
            new AccessTokenInput(
                issued.Session.Id,
                issued.User.Id,
                issued.User.DisplayName,
                issued.User.Email,
                issued.User.SecurityVersion,
                issued.ActiveWorkshop?.WorkshopId,
                issued.ActiveWorkshop?.Role,
                issued.ActiveWorkshop?.MemberId),
            now);

        var userDto = new StaffUserDto(
            issued.User.Id,
            issued.User.DisplayName,
            issued.User.Email,
            issued.User.Phone,
            issued.User.EmailVerified);

        return new AuthSessionResponse(
            access.AccessToken,
            refreshPlaintext,
            access.ExpiresAt,
            issued.Session.ExpiresAt,
            issued.Session.Id,
            userDto,
            issued.ActiveWorkshop,
            issued.Workshops);
    }
}
