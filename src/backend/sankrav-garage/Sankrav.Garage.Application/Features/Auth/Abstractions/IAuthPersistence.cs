using ErrorOr;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Application.Features.Auth.Abstractions;

public sealed record SessionIssueResult(
    StaffUser User,
    StaffSession Session,
    WorkshopSummaryDto? ActiveWorkshop,
    IReadOnlyList<WorkshopSummaryDto> Workshops);

public sealed record VerifyEmailPersistenceInput(
    string EmailNormalized,
    string Code,
    string RefreshTokenHash,
    DateTimeOffset RefreshExpiresAt,
    DateTimeOffset Now);

public sealed record SignInPersistenceInput(
    Guid StaffUserId,
    Guid? PreferredWorkshopId,
    string RefreshTokenHash,
    DateTimeOffset RefreshExpiresAt,
    DateTimeOffset Now);

public sealed record RotateSessionPersistenceInput(
    string PresentedRefreshHash,
    Guid? SwitchWorkshopId,
    string SuccessorRefreshHash,
    DateTimeOffset SuccessorRefreshExpiresAt,
    DateTimeOffset Now);

public sealed record ConfirmPasswordResetPersistenceInput(
    string EmailNormalized,
    string Code,
    string NewPasswordHash,
    DateTimeOffset Now);

public sealed record UpdateUnverifiedRegistrationInput(
    Guid StaffUserId,
    string DisplayName,
    string PasswordHash,
    string? Phone,
    AuthVerificationCode VerificationCode,
    DateTimeOffset Now);

public interface IAuthPersistence
{
    Task<StaffUser?> FindUserByEmailAsync(string emailNormalized, CancellationToken cancellationToken);
    Task<StaffUser?> FindUserByIdAsync(Guid staffUserId, CancellationToken cancellationToken);
    Task<bool> RegisterUserWithCodeAsync(StaffUser user, AuthVerificationCode code, CancellationToken cancellationToken);
    Task<bool> UpdateUnverifiedRegistrationWithCodeAsync(
        UpdateUnverifiedRegistrationInput input,
        CancellationToken cancellationToken);
    Task SaveVerificationCodeAsync(AuthVerificationCode code, CancellationToken cancellationToken);
    Task<ErrorOr<SessionIssueResult>> VerifyEmailAndCreateSessionAsync(
        VerifyEmailPersistenceInput input,
        CancellationToken cancellationToken);
    Task<ErrorOr<SessionIssueResult>> CreateSignInSessionAsync(
        SignInPersistenceInput input,
        CancellationToken cancellationToken);
    Task<ErrorOr<SessionIssueResult>> RotateSessionAsync(
        RotateSessionPersistenceInput input,
        CancellationToken cancellationToken);
    Task RevokeSessionAsync(
        string? refreshTokenHash,
        Guid? sessionId,
        Guid? staffUserId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken);
    Task<ErrorOr<Success>> ConfirmPasswordResetAsync(
        ConfirmPasswordResetPersistenceInput input,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<WorkshopSummaryDto>> GetActiveWorkshopsAsync(
        Guid staffUserId,
        CancellationToken cancellationToken);
}
