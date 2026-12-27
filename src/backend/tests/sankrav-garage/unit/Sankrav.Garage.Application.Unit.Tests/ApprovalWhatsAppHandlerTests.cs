using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Approvals.Messages;
using Wolverine;

namespace Sankrav.Garage.Application.Unit.Tests;

/// <summary>The job, the customer and WhatsApp can all change while a private approval link is on its way.</summary>
public sealed class ApprovalWhatsAppHandlerTests
{
    private const string Hash = "hash-1";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private readonly ICustomerMessaging _messaging = Substitute.For<ICustomerMessaging>();
    private readonly IApprovalPersistence _persistence = Substitute.For<IApprovalPersistence>();
    private readonly IMessageBus _bus = Substitute.For<IMessageBus>();

    [Theory]
    [InlineData(ApprovalLinkState.Superseded, false)]
    [InlineData(ApprovalLinkState.ContactChanged, true)]
    public async Task ALinkThatIsNoLongerCurrent_IsNotSent_AndOnlyAChangedContactGoesByEmail(ApprovalLinkState state, bool byEmail)
    {
        var command = Command(withEmail: true);
        Answer(state);

        await CreateSut().Handle(command with { Attempt = 2 }, CancellationToken.None);

        await _messaging.DidNotReceiveWithAnyArgs().RegisterConsentAsync(default!, default);
        await _messaging.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
        await _bus.Received(byEmail ? 1 : 0).PublishAsync(
            Arg.Any<DispatchApprovalRequestEmailMessage>(), Arg.Any<DeliveryOptions>());
    }

    /// <summary>Messages took it on the last attempt: that is no reason to send the link by email too.</summary>
    [Fact]
    public async Task AMessageHandedOverOnTheLastAttempt_IsFollowedLikeAnyOther()
    {
        var command = Command(withEmail: true);
        Answer(ApprovalLinkState.Current);
        _messaging.RegisterConsentAsync(command.Consent, Arg.Any<CancellationToken>()).Returns(ConsentOutcome.Registered);
        _messaging.SendAsync(command.Message, Arg.Any<CancellationToken>()).Returns(CustomerMessageOutcome.Queued);

        await CreateSut().Handle(command with { Attempt = 2 }, CancellationToken.None);

        await _bus.Received(1).PublishAsync(
            Arg.Is<DispatchApprovalWhatsAppMessage>(m => m.Attempt == 1 && m.IsHandedOver), Arg.Any<DeliveryOptions>());
        await _bus.DidNotReceiveWithAnyArgs().PublishAsync(default(DispatchApprovalRequestEmailMessage)!);
    }

    /// <summary>Until it expires WhatsApp may still deliver it, and then the customer would get the link twice.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AnUncertainMessage_IsFollowedUntilItExpires_AndOnlyThenGoesByEmailOrFails(bool withEmail, bool isExpired)
    {
        var command = Command(withEmail) with { IsHandedOver = true, Attempt = 9 };
        command = isExpired ? command with { Message = command.Message with { ExpiresAt = Now.AddSeconds(-1) } } : command;
        Answer(ApprovalLinkState.Current);
        _messaging.GetStatusAsync(command.Message.MessageId, Arg.Any<CancellationToken>()).Returns((MessageDeliveryStatus?)null);

        await CreateSut().Handle(command, CancellationToken.None);

        await _bus.Received(isExpired ? 0 : 1).PublishAsync(
            Arg.Is<DispatchApprovalWhatsAppMessage>(m => m.Attempt == 10), Arg.Any<DeliveryOptions>());
        await _bus.Received(isExpired && withEmail ? 1 : 0).PublishAsync(
            Arg.Any<DispatchApprovalRequestEmailMessage>(), Arg.Any<DeliveryOptions>());
        await _persistence.Received(isExpired && !withEmail ? 1 : 0).RecordEmailResultAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Hash, false, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    /// <summary>The confirmation of an earlier attempt was lost, but Messages has the message.</summary>
    [Fact]
    public async Task ARepeatedAttempt_FirstAsksWhetherTheMessageArrived()
    {
        var command = Command(withEmail: true);
        Answer(ApprovalLinkState.ContactChanged);
        _messaging.GetStatusAsync(command.Message.MessageId, Arg.Any<CancellationToken>())
            .Returns(new MessageDeliveryStatus("Delivered", null, 1, false));

        await CreateSut().Handle(command with { Attempt = 2 }, CancellationToken.None);

        await _messaging.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
        Assert.Empty(_bus.ReceivedCalls());
        await _persistence.Received(1).RecordEmailResultAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Hash, true, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    /// <summary>WhatsApp can report a failure minutes after it took the message. No report at all is no failure.</summary>
    [Theory]
    [InlineData("Accepted", false, false, true)]
    [InlineData("Accepted", true, false, false)]
    [InlineData("Failed", false, true, false)]
    [InlineData("Unknown", true, false, false)]
    [InlineData("Read", false, false, false)]
    public async Task AMessageThatWhatsAppTook_IsFollowed_AndGoesByEmailOnlyWhenItFailed(
        string state, bool isExpired, bool byEmail, bool isFollowed)
    {
        var command = Command(withEmail: true) with { IsHandedOver = true, IsSent = true, Attempt = 3 };
        command = isExpired ? command with { Message = command.Message with { ExpiresAt = Now.AddSeconds(-1) } } : command;
        Answer(ApprovalLinkState.Current);
        _messaging.GetStatusAsync(command.Message.MessageId, Arg.Any<CancellationToken>())
            .Returns(new MessageDeliveryStatus(state, null, 2, false));

        await CreateSut().Handle(command, CancellationToken.None);

        await _bus.Received(isFollowed ? 1 : 0).PublishAsync(
            Arg.Is<DispatchApprovalWhatsAppMessage>(m => m.IsSent && m.Attempt == 4), Arg.Any<DeliveryOptions>());
        await _bus.Received(byEmail ? 1 : 0).PublishAsync(
            Arg.Any<DispatchApprovalRequestEmailMessage>(), Arg.Any<DeliveryOptions>());
        await _persistence.DidNotReceiveWithAnyArgs().RecordEmailResultAsync(default, default, default!, default, default, default);
    }

    /// <summary>It may be with the customer already, so the email waits until that is known or the message expired.</summary>
    [Fact]
    public async Task AfterAnUnconfirmedAttempt_AWithdrawnConsentStopsTheSending_ButNotTheFollowing()
    {
        var command = Command(withEmail: true);
        Answer(ApprovalLinkState.Current);
        _messaging.RegisterConsentAsync(command.Consent, Arg.Any<CancellationToken>()).Returns(ConsentOutcome.Registered);
        _messaging.SendAsync(command.Message, Arg.Any<CancellationToken>()).Returns(CustomerMessageOutcome.Unavailable);
        await CreateSut().Handle(command, CancellationToken.None);
        Answer(ApprovalLinkState.ContactChanged);

        await CreateSut().Handle(command with { Attempt = 2, MayHaveLeft = true }, CancellationToken.None);

        await _messaging.Received(1).SendAsync(Arg.Any<CustomerMessage>(), Arg.Any<CancellationToken>());
        await _bus.Received(2).PublishAsync(
            Arg.Is<DispatchApprovalWhatsAppMessage>(m => m.MayHaveLeft), Arg.Any<DeliveryOptions>());
        await _bus.DidNotReceiveWithAnyArgs().PublishAsync(default(DispatchApprovalRequestEmailMessage)!);
    }

    [Theory]
    [InlineData(ConsentOutcome.Registered)]
    [InlineData(ConsentOutcome.Rejected)]
    public async Task AfterAnUnconfirmedAttempt_ALaterRefusalDoesNotStartTheEmailEither(ConsentOutcome consent)
    {
        var command = Command(withEmail: true);
        command = command with { Attempt = 2, MayHaveLeft = true, Consent = command.Consent with { AnsweredAt = Now.AddHours(-1) } };
        Answer(ApprovalLinkState.Current);
        _messaging.RegisterConsentAsync(command.Consent, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Answer(ApprovalLinkState.ContactChanged);
            return consent;
        });

        await CreateSut().Handle(command, CancellationToken.None);

        await _messaging.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
        await _bus.Received(1).PublishAsync(
            Arg.Is<DispatchApprovalWhatsAppMessage>(m => m.Attempt == 3 && m.MayHaveLeft), Arg.Any<DeliveryOptions>());
        await _bus.DidNotReceiveWithAnyArgs().PublishAsync(default(DispatchApprovalRequestEmailMessage)!);
    }

    [Fact]
    public async Task ALinkReplacedWhileTheConsentWasRegistered_IsNotSent()
    {
        var command = Command(withEmail: true);
        Answer(ApprovalLinkState.Current);
        _messaging.RegisterConsentAsync(command.Consent, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Answer(ApprovalLinkState.Superseded);
            return ConsentOutcome.Registered;
        });

        await CreateSut().Handle(command, CancellationToken.None);

        await _messaging.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
        Assert.Empty(_bus.ReceivedCalls());
    }

    private void Answer(ApprovalLinkState state)
    {
        _persistence.CheckLinkAsync(Arg.Any<ApprovalLinkCheck>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(state);
        _persistence.FallBackToEmailAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Hash, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    private ApprovalWhatsAppHandler CreateSut()
    {
        var primitives = Substitute.For<IDocumentAccessCodePrimitives>();
        primitives.EmailRetryDelays.Returns([TimeSpan.FromSeconds(5)]);
        return new ApprovalWhatsAppHandler(
            _messaging, _persistence, primitives, _bus, TimeProvider.System, NullLogger<ApprovalWhatsAppHandler>.Instance);
    }

    private static DispatchApprovalWhatsAppMessage Command(bool withEmail)
    {
        var message = new CustomerMessage
        {
            MessageId = Guid.NewGuid(),
            PhoneNumber = "+919000011111",
            ConsentReference = "consent-1",
            TransactionReference = "job-1",
            TemplateKey = "garage_estimate_ready",
            Locale = "en-US",
            Revision = 1,
            Category = "UTILITY",
            RequestedAt = Now,
            ExpiresAt = Now.AddHours(1),
        };
        return new DispatchApprovalWhatsAppMessage(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Hash,
            new CustomerConsent("consent-1", message.TemplateKey, message.PhoneNumber, Now),
            message)
        {
            Fallback = withEmail
                ? new ApprovalRequestEmailMessage(
                    "ravi@example.com", "Apex Motors", "MH12AB1234", 1, "https://garage.test/a/x", Now, "Asia/Kolkata", "en-IN")
                : null,
        };
    }
}
