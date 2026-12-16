using ErrorOr;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Sankrav.Garage.Application.Features.Auth.Messages;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Wolverine;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class AuthHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    private readonly IAuthPersistence _persistence = Substitute.For<IAuthPersistence>();
    private readonly IPasswordHashing _hashing = Substitute.For<IPasswordHashing>();
    private readonly IOpaqueTokenPrimitives _tokens = Substitute.For<IOpaqueTokenPrimitives>();
    private readonly IAccessTokenIssuer _issuer = Substitute.For<IAccessTokenIssuer>();
    private readonly IAuthEmailSender _emailSender = Substitute.For<IAuthEmailSender>();
    private readonly IMessageBus _messageBus = Substitute.For<IMessageBus>();
    private readonly ICurrentStaffContext _currentStaff = Substitute.For<ICurrentStaffContext>();
    private readonly TimeProvider _time = CreateFixedTime(Now);

    public AuthHandlerTests()
    {
        _hashing.Hash(Arg.Any<string>()).Returns("bcrypt-hash");
        _tokens.CreateNumericCode(Arg.Any<int>()).Returns("123456");
        _tokens.HashVerificationCode(Arg.Any<Guid>(), Arg.Any<VerificationPurpose>(), Arg.Any<string>())
            .Returns("CODEHASH");
        _tokens.CreateToken().Returns(new OpaqueToken("plain-refresh", "REFRESH_HASH"));
        _tokens.HashToken(Arg.Any<string>()).Returns("PRESENTED_HASH");
        _issuer.Issue(Arg.Any<AccessTokenInput>(), Arg.Any<DateTimeOffset>())
            .Returns(new IssuedAccessToken("jwt-access", Now.AddMinutes(15)));
    }

    [Fact]
    public async Task Register_NewUser_SavesAndPublishesVerificationEmailWithGenericReply()
    {
        _persistence.FindUserByEmailAsync("owner@garage.in", Arg.Any<CancellationToken>()).Returns((StaffUser?)null);
        _persistence.RegisterUserWithCodeAsync(Arg.Any<StaffUser>(), Arg.Any<AuthVerificationCode>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new RegisterCommandHandler(_persistence, _tokens, _messageBus, _time);

        var result = await handler.Handle(new RegisterCommand("Asha", "owner@garage.in"), CancellationToken.None);

        Assert.False(result.IsError);
        Assert.Equal(RegisterCommandHandler.AcceptedMessage, result.Value.Message);
        await _messageBus.Received(1).PublishAsync(
            Arg.Is<DispatchVerificationEmailMessage>(m =>
                m.Message.RecipientEmail == "owner@garage.in" && m.Message.Code == "123456"),
            Arg.Any<DeliveryOptions?>());
    }

    [Fact]
    public async Task AuthEmailDispatchHandlers_SwallowOutagesWithoutThrowing()
    {
        _emailSender.SendEmailVerificationAsync(Arg.Any<VerificationEmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("SMTP down"));
        _emailSender.SendPasswordResetAsync(Arg.Any<PasswordResetEmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("SMTP timeout"));

        var dispatcher = new AuthEmailDispatchHandler(_emailSender, NullLogger<AuthEmailDispatchHandler>.Instance);
        await dispatcher.Handle(
            new DispatchVerificationEmailMessage(new VerificationEmailMessage("a@g.in", "Asha", "123456", Now.AddMinutes(15))),
            CancellationToken.None);
        await dispatcher.Handle(
            new DispatchPasswordResetEmailMessage(new PasswordResetEmailMessage("a@g.in", "Asha", "654321", Now.AddMinutes(15))),
            CancellationToken.None);
    }

    [Fact]
    public async Task Register_ExistingVerifiedUser_DoesNotPublishEmailAndReturnsSameReply()
    {
        var verified = StaffUser.CreateWithEmail("Asha", "owner@garage.in", "h", true, Now);
        _persistence.FindUserByEmailAsync("owner@garage.in", Arg.Any<CancellationToken>()).Returns(verified);

        var handler = new RegisterCommandHandler(_persistence, _tokens, _messageBus, _time);

        var result = await handler.Handle(new RegisterCommand("Asha", "owner@garage.in"), CancellationToken.None);

        Assert.False(result.IsError);
        Assert.Equal(RegisterCommandHandler.AcceptedMessage, result.Value.Message);
        await _messageBus.DidNotReceiveWithAnyArgs().PublishAsync(default(DispatchVerificationEmailMessage)!, default);
    }

    [Fact]
    public async Task Register_ExistingUnverifiedUser_IssuesAdditionalCodeWithPendingDisplayName()
    {
        var unverified = StaffUser.CreateWithEmail("First", "owner@garage.in", StaffUser.UnsetPasswordSentinel, false, Now);
        _persistence.FindUserByEmailAsync("owner@garage.in", Arg.Any<CancellationToken>()).Returns(unverified);
        _persistence.SaveVerificationCodeIfAllowedAsync(
                unverified.Id,
                Arg.Any<AuthVerificationCode>(),
                Now,
                Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new RegisterCommandHandler(_persistence, _tokens, _messageBus, _time);

        var result = await handler.Handle(new RegisterCommand("Asha", "owner@garage.in"), CancellationToken.None);

        Assert.False(result.IsError);
        await _persistence.Received(1).SaveVerificationCodeIfAllowedAsync(
            unverified.Id,
            Arg.Is<AuthVerificationCode>(c => c.PendingDisplayName == "Asha"),
            Now,
            Arg.Any<CancellationToken>());
        await _messageBus.Received(1).PublishAsync(
            Arg.Any<DispatchVerificationEmailMessage>(),
            Arg.Any<DeliveryOptions?>());
    }

    [Fact]
    public async Task ResendVerification_PublishesAsyncEmailWhenAllowed()
    {
        var unverified = StaffUser.CreateWithEmail("Asha", "owner@garage.in", StaffUser.UnsetPasswordSentinel, false, Now);
        _persistence.FindUserByEmailAsync("owner@garage.in", Arg.Any<CancellationToken>()).Returns(unverified);
        _persistence.SaveVerificationCodeIfAllowedAsync(
                unverified.Id,
                Arg.Any<AuthVerificationCode>(),
                Now,
                Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new ResendVerificationCommandHandler(_persistence, _tokens, _messageBus, _time);

        var result = await handler.Handle(new ResendVerificationCommand("owner@garage.in"), CancellationToken.None);
        Assert.False(result.IsError);
        Assert.Equal(RegisterCommandHandler.AcceptedMessage, result.Value.Message);
        await _messageBus.Received(1).PublishAsync(
            Arg.Any<DispatchVerificationEmailMessage>(),
            Arg.Any<DeliveryOptions?>());
    }

    [Fact]
    public async Task VerifyEmail_SuccessAndFailurePaths()
    {
        var user = StaffUser.CreateWithEmail("Asha", "owner@garage.in", "bcrypt-hash", true, Now);
        var session = StaffSession.Create(new SessionCreateInput(user.Id, null, 1, "REFRESH_HASH", Now.AddDays(14)), Now);
        _persistence.VerifyEmailAndCreateSessionAsync(Arg.Any<VerifyEmailPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(new SessionIssueResult(user, session, null, []));

        var handler = new VerifyEmailCommandHandler(_persistence, _hashing, _tokens, _issuer, _time);
        var ok = await handler.Handle(new VerifyEmailCommand("owner@garage.in", "123456", "StrongPass123!"), CancellationToken.None);

        Assert.False(ok.IsError);
        Assert.Equal("jwt-access", ok.Value.AccessToken);
        Assert.Equal("plain-refresh", ok.Value.RefreshToken);

        _persistence.VerifyEmailAndCreateSessionAsync(Arg.Any<VerifyEmailPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(GarageErrors.Auth.InvalidVerificationCode);
        var err = await handler.Handle(new VerifyEmailCommand("owner@garage.in", "000000", "StrongPass123!"), CancellationToken.None);
        Assert.True(err.IsError);
    }

    [Fact]
    public async Task SignIn_ValidatesCredentialsVerificationAndActiveFlag()
    {
        var handler = new SignInCommandHandler(_persistence, _hashing, _tokens, _issuer, _time);

        // Unknown email triggers dummy bcrypt verify
        _persistence.FindUserByEmailAsync("none@garage.in", Arg.Any<CancellationToken>()).Returns((StaffUser?)null);
        var unknown = await handler.Handle(new SignInCommand("none@garage.in", "Pass1234!"), CancellationToken.None);
        Assert.Equal(GarageErrors.Auth.InvalidCredentials, unknown.FirstError);
        _hashing.Received(1).Verify("Pass1234!", Arg.Any<string>());

        // Inactive account
        var inactive = StaffUser.CreateWithEmail("Asha", "a@g.in", "hash", true, Now);
        inactive.Deactivate(Now);
        _persistence.FindUserByEmailAsync("a@g.in", Arg.Any<CancellationToken>()).Returns(inactive);
        _hashing.Verify("Pass1234!", "hash").Returns(true);
        var inactiveRes = await handler.Handle(new SignInCommand("a@g.in", "Pass1234!"), CancellationToken.None);
        Assert.Equal(GarageErrors.Auth.AccountInactive, inactiveRes.FirstError);

        // Unverified account
        var unverified = StaffUser.CreateWithEmail("Asha", "u@g.in", "hash", false, Now);
        _persistence.FindUserByEmailAsync("u@g.in", Arg.Any<CancellationToken>()).Returns(unverified);
        var unverifiedRes = await handler.Handle(new SignInCommand("u@g.in", "Pass1234!"), CancellationToken.None);
        Assert.Equal(GarageErrors.Auth.EmailNotVerified, unverifiedRes.FirstError);

        // Success
        var active = StaffUser.CreateWithEmail("Asha", "ok@g.in", "hash", true, Now);
        var session = StaffSession.Create(new SessionCreateInput(active.Id, null, 1, "REFRESH_HASH", Now.AddDays(14)), Now);
        _persistence.FindUserByEmailAsync("ok@g.in", Arg.Any<CancellationToken>()).Returns(active);
        _persistence.CreateSignInSessionAsync(Arg.Any<SignInPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(new SessionIssueResult(active, session, null, []));
        var ok = await handler.Handle(new SignInCommand("ok@g.in", "Pass1234!"), CancellationToken.None);
        Assert.False(ok.IsError);
        Assert.Equal("jwt-access", ok.Value.AccessToken);
    }

    [Fact]
    public async Task RefreshAndSignOut_WorkCleanly()
    {
        var user = StaffUser.CreateWithEmail("Asha", "ok@g.in", "hash", true, Now);
        var wsId = Guid.NewGuid();
        var summary = new WorkshopSummaryDto(wsId, "Apex", WorkshopRole.Owner, Guid.NewGuid());
        var session = StaffSession.Create(new SessionCreateInput(user.Id, wsId, 1, "REFRESH_HASH", Now.AddDays(14)), Now);

        _persistence.RotateSessionAsync(Arg.Any<RotateSessionPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(new SessionIssueResult(user, session, summary, [summary]));
        var refreshHandler = new RefreshSessionCommandHandler(_persistence, _tokens, _issuer, _time);
        var refreshed = await refreshHandler.Handle(new RefreshSessionCommand("old-token", wsId), CancellationToken.None);
        Assert.False(refreshed.IsError);
        Assert.Equal(wsId, refreshed.Value.ActiveWorkshop?.WorkshopId);

        var signOutHandler = new SignOutCommandHandler(_persistence, _tokens, _currentStaff, _time);
        Assert.False((await signOutHandler.Handle(new SignOutCommand(), CancellationToken.None)).IsError);
        Assert.False((await signOutHandler.Handle(new SignOutCommand("raw-token"), CancellationToken.None)).IsError);
        await _persistence.Received(1).RevokeSessionAsync(
            "PRESENTED_HASH", null, null, "signed-out", Now, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PasswordResetAndCurrentStaff_WorkCleanly()
    {
        var user = StaffUser.CreateWithEmail("Asha", "ok@g.in", "hash", true, Now);
        var wsId = Guid.NewGuid();
        var summary = new WorkshopSummaryDto(wsId, "Apex", WorkshopRole.Owner, Guid.NewGuid());

        _persistence.FindUserByEmailAsync("ok@g.in", Arg.Any<CancellationToken>()).Returns(user);
        _persistence.SaveVerificationCodeIfAllowedAsync(user.Id, Arg.Any<AuthVerificationCode>(), Now, Arg.Any<CancellationToken>())
            .Returns(true);
        var resetReqHandler = new RequestPasswordResetCommandHandler(_persistence, _tokens, _messageBus, _time);
        var resetReq = await resetReqHandler.Handle(new RequestPasswordResetCommand("ok@g.in"), CancellationToken.None);
        Assert.Equal(RequestPasswordResetCommandHandler.AcceptedMessage, resetReq.Value.Message);

        _persistence.ConfirmPasswordResetAsync(Arg.Any<ConfirmPasswordResetPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success);
        var resetConfirmHandler = new ConfirmPasswordResetCommandHandler(_persistence, _hashing, _time);
        var confirmed = await resetConfirmHandler.Handle(
            new ConfirmPasswordResetCommand("ok@g.in", "123456", "NewPass123!"),
            CancellationToken.None);
        Assert.False(confirmed.IsError);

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
        Assert.False(new RegisterCommandValidator().Validate(new RegisterCommand("", "bad")).IsValid);
        Assert.False(new ResendVerificationCommandValidator().Validate(new ResendVerificationCommand("bad")).IsValid);
        Assert.False(new VerifyEmailCommandValidator().Validate(new VerifyEmailCommand("a@b.com", "abc", "short")).IsValid);
        Assert.False(new SignInCommandValidator().Validate(new SignInCommand("bad", "")).IsValid);
        Assert.False(new RefreshSessionCommandValidator().Validate(new RefreshSessionCommand("")).IsValid);
        Assert.False(new RequestPasswordResetCommandValidator().Validate(new RequestPasswordResetCommand("")).IsValid);
        Assert.False(new ConfirmPasswordResetCommandValidator().Validate(new ConfirmPasswordResetCommand("a@b.com", "12", "123")).IsValid);
    }

    private static TimeProvider CreateFixedTime(DateTimeOffset utcNow)
    {
        var provider = Substitute.For<TimeProvider>();
        provider.GetUtcNow().Returns(utcNow);
        return provider;
    }
}
