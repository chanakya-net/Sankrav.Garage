using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Abstractions.Security;

public sealed record OpaqueToken(string Plaintext, string Hash)
{
    public override string ToString() => nameof(OpaqueToken);
}

public interface IPasswordHashing
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

public interface IOpaqueTokenPrimitives
{
    OpaqueToken CreateToken();
    OpaqueToken CreateToken(int secretBytes);
    string HashToken(string plaintext);
    string CreateNumericCode(int digits = 6);
    string HashVerificationCode(Guid staffUserId, VerificationPurpose purpose, string code);
    bool FixedTimeEqualsHex(string expectedHex, string actualHex);
}

public sealed record SessionClaims(
    Guid SessionId,
    Guid StaffUserId,
    long SecurityVersion,
    Guid? WorkshopId,
    WorkshopRole? WorkshopRole);

public sealed record IssuedAccessToken(string AccessToken, DateTimeOffset ExpiresAt);

public sealed record AccessTokenInput(
    Guid SessionId,
    Guid StaffUserId,
    string DisplayName,
    string? Email,
    long SecurityVersion,
    Guid? WorkshopId,
    WorkshopRole? WorkshopRole,
    Guid? MemberId);

public interface IAccessTokenIssuer
{
    IssuedAccessToken Issue(AccessTokenInput input, DateTimeOffset now);
}

public sealed record LiveSessionAuthorityResult(
    bool IsValid,
    Guid? ActiveMemberId = null,
    WorkshopRole? LiveRole = null);

public interface ILiveSessionAuthority
{
    Task<LiveSessionAuthorityResult> ValidateAsync(SessionClaims claims, CancellationToken cancellationToken);
}

public interface ICurrentStaffContext
{
    bool IsAuthenticated { get; }
    Guid StaffUserId { get; }
    Guid SessionId { get; }
    long SecurityVersion { get; }
    Guid? WorkshopId { get; }
    WorkshopRole? WorkshopRole { get; }
    Guid? MemberId { get; }
}
