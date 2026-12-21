using ErrorOr;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Push.Abstractions;
using Sankrav.Garage.Application.Features.Push.Handlers;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class PushTokenHandlerTests
{
    private static readonly Guid WorkshopId = Guid.NewGuid();
    private static readonly Guid MemberId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid SessionId = Guid.NewGuid();
    private readonly IPushBindingPersistence _persistence = Substitute.For<IPushBindingPersistence>();
    private readonly ICurrentStaffContext _staff = Substitute.For<ICurrentStaffContext>();
    private readonly PushTokenHandler _handler;

    public PushTokenHandlerTests()
    {
        _staff.IsAuthenticated.Returns(true);
        _staff.StaffUserId.Returns(UserId);
        _staff.SessionId.Returns(SessionId);
        _staff.WorkshopId.Returns(WorkshopId);
        _staff.MemberId.Returns(MemberId);
        _staff.WorkshopRole.Returns(WorkshopRole.Mechanic);
        _persistence.RegisterAsync(Arg.Any<RegisterPushBindingInput>(), Arg.Any<CancellationToken>()).Returns(Result.Success);
        _handler = new PushTokenHandler(_persistence, _staff, TimeProvider.System);
    }

    [Fact]
    public async Task Register_TakesWhoFromTheSession_AndTrimsTheToken()
    {
        var installation = Guid.NewGuid();
        var binding = Guid.NewGuid();
        var result = await _handler.Handle(
            new RegisterPushTokenCommand("  fcm-token  ", "Android", installation, WorkshopId, binding),
            CancellationToken.None);

        Assert.False(result.IsError);
        await _persistence.Received(1).RegisterAsync(
            Arg.Is<RegisterPushBindingInput>(i =>
                i.Scope.WorkshopId == WorkshopId
                && i.Scope.MemberId == MemberId
                && i.StaffUserId == UserId
                && i.SessionId == SessionId
                && i.InstallationId == installation
                && i.BindingId == binding
                && i.Token == "fcm-token"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Register_ForAnotherWorkshopOrWithoutOne_IsWorkshopMismatch()
    {
        var other = await _handler.Handle(
            new RegisterPushTokenCommand("t", "Android", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()),
            CancellationToken.None);
        _staff.WorkshopId.Returns((Guid?)null);
        var none = await _handler.Handle(
            new RegisterPushTokenCommand("t", "Android", Guid.NewGuid(), WorkshopId, Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal("Push.WorkshopMismatch", other.FirstError.Code);
        Assert.Equal("Push.WorkshopMismatch", none.FirstError.Code);
        await _persistence.DidNotReceiveWithAnyArgs().RegisterAsync(default!, default);
    }

    [Fact]
    public async Task Register_ReportsEveryShapeProblemWithItsOwnCode()
    {
        var result = await _handler.Handle(
            new RegisterPushTokenCommand(null, "android", Guid.Empty, WorkshopId, Guid.Empty),
            CancellationToken.None);

        Assert.Equal(
            ["Push.InvalidToken", "Push.UnsupportedPlatform", "Push.InvalidInstallation", "Push.InvalidBinding"],
            result.Errors.Select(e => e.Code).ToArray());
        Assert.All(result.Errors, e => Assert.Equal(ErrorType.Validation, e.Type));
        var tooLong = await _handler.Handle(
            new RegisterPushTokenCommand(
                new string('x', DevicePushBinding.TokenMaxLength + 1),
                "Android",
                Guid.NewGuid(),
                WorkshopId,
                Guid.NewGuid()),
            CancellationToken.None);
        Assert.Equal("Push.InvalidToken", tooLong.FirstError.Code);
    }

    [Theory]
    [InlineData("fcm\0token")]
    [InlineData("fcm\ttoken")]
    [InlineData("fcm token")]
    [InlineData("fcm\u00e9token")]
    [InlineData("fcm\u007ftoken")]
    public async Task Register_ATokenWithControlWhitespaceOrNonAsciiCharacters_IsInvalid(string token)
    {
        var result = await _handler.Handle(
            new RegisterPushTokenCommand(token, "Android", Guid.NewGuid(), WorkshopId, Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal("Push.InvalidToken", Assert.Single(result.Errors).Code);
        await _persistence.DidNotReceiveWithAnyArgs().RegisterAsync(default!, default);
    }

    [Fact]
    public async Task Unregister_IsDoneForAnySignedInCaller_AndPassesTheSessionIdentity()
    {
        var installation = Guid.NewGuid();
        var binding = Guid.NewGuid();
        var done = await _handler.Handle(new UnregisterPushTokenCommand(installation, binding), CancellationToken.None);
        var empty = await _handler.Handle(new UnregisterPushTokenCommand(Guid.Empty, binding), CancellationToken.None);

        Assert.False(done.IsError);
        Assert.False(empty.IsError);
        await _persistence.Received(1).UnregisterAsync(
            new UnregisterPushBindingInput(UserId, SessionId, installation, binding),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void PushMessage_CarriesOnlyTheTypeAndIds_AndNeverPrintsTheToken()
    {
        var binding = Guid.NewGuid();
        var alert = Guid.NewGuid();
        var message = new PushMessage("secret-fcm-token", binding, alert);

        Assert.Equal(["alertId", "bindingId", "type"], message.Data.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("staff_alert", message.Data["type"]);
        Assert.Equal(alert.ToString("D"), message.Data["alertId"]);
        Assert.Equal(binding.ToString("D"), message.Data["bindingId"]);
        Assert.DoesNotContain("secret", message.ToString(), StringComparison.Ordinal);
        var command = new RegisterPushTokenCommand("secret", "Android", alert, alert, alert);
        Assert.DoesNotContain("secret", command.ToString(), StringComparison.Ordinal);
    }
}
