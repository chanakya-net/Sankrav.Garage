using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class AuthHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    private readonly IAuthPersistence _persistence = Substitute.For<IAuthPersistence>();
    private readonly IOpaqueTokenPrimitives _tokens = Substitute.For<IOpaqueTokenPrimitives>();
    private readonly IAccessTokenIssuer _issuer = Substitute.For<IAccessTokenIssuer>();
    private readonly ICurrentStaffContext _currentStaff = Substitute.For<ICurrentStaffContext>();
    private readonly TimeProvider _time = CreateFixedTime(Now);

    public AuthHandlerTests()
    {
        _tokens.CreateToken().Returns(new OpaqueToken("plain-refresh", "REFRESH_HASH"));
        _tokens.HashToken(Arg.Any<string>()).Returns("PRESENTED_HASH");
        _issuer.Issue(Arg.Any<AccessTokenInput>(), Arg.Any<DateTimeOffset>())
            .Returns(new IssuedAccessToken("jwt-access", Now.AddMinutes(15)));
    }

    [Fact]
    public async Task RefreshAndSignOut_WorkCleanly()
    {
        var user = StaffUser.FromAccount("Asha", "ok@g.in", Now);
        var wsId = Guid.NewGuid();
        var summary = new WorkshopSummaryDto(wsId, "Apex", WorkshopRole.Owner, Guid.NewGuid());
        var session = StaffSession.Create(new SessionCreateInput(user.Id, wsId, 1, "REFRESH_HASH", Now.AddDays(14)), Now);

        _persistence.RotateSessionAsync(Arg.Any<RotateSessionPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(new SessionIssueResult(user, session, summary, [summary]));
        var refreshHandler = new RefreshSessionCommandHandler(_persistence, _tokens, _issuer, _time);
        var refreshed = await refreshHandler.Handle(new RefreshSessionCommand("old-token", wsId), CancellationToken.None);
        Assert.False(refreshed.IsError);
        Assert.Equal(wsId, refreshed.Value.ActiveWorkshop?.WorkshopId);

        var signOutHandler = new SignOutCommandHandler(_persistence, _tokens, _currentStaff, _time, Substitute.For<ISignOutTokens>());
        Assert.False((await signOutHandler.Handle(new SignOutCommand(), CancellationToken.None)).IsError);
        Assert.False((await signOutHandler.Handle(new SignOutCommand("raw-token"), CancellationToken.None)).IsError);
        await _persistence.Received(1).RevokeSessionAsync(
            "PRESENTED_HASH", null, null, "signed-out", Now, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CurrentStaff_WorkCleanly()
    {
        var user = StaffUser.FromAccount("Asha", "ok@g.in", Now);
        var wsId = Guid.NewGuid();
        var summary = new WorkshopSummaryDto(wsId, "Apex", WorkshopRole.Owner, Guid.NewGuid());

        _currentStaff.IsAuthenticated.Returns(true);
        _currentStaff.StaffUserId.Returns(user.Id);
        _currentStaff.WorkshopId.Returns(wsId);
        _persistence.FindUserByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        _persistence.GetActiveWorkshopsAsync(user.Id, Arg.Any<CancellationToken>()).Returns([summary]);

        var meHandler = new GetCurrentStaffQueryHandler(_persistence, _currentStaff);
        var me = await meHandler.Handle(new GetCurrentStaffQuery(), CancellationToken.None);
        Assert.False(me.IsError);
        Assert.Equal(wsId, me.Value.ActiveWorkshop?.WorkshopId);
    }

    [Fact]
    public void AuthValidators_RejectInvalidPayloads()
    {
        Assert.False(new RefreshSessionCommandValidator().Validate(new RefreshSessionCommand("")).IsValid);
    }

    private static TimeProvider CreateFixedTime(DateTimeOffset utcNow)
    {
        var provider = Substitute.For<TimeProvider>();
        provider.GetUtcNow().Returns(utcNow);
        return provider;
    }
}
