using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Messages;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Application.Unit.Tests;

/// <summary>
/// WhatsApp may or may not have delivered the code. Sending the same code by email is harmless, and a customer without
/// a code cannot open the receipt. So the email goes out, but only after the last status check.
/// </summary>
public sealed class DocumentWhatsAppHandlerTests
{
    private const string Hash = "hash-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
    private readonly ICustomerMessaging _messaging = Substitute.For<ICustomerMessaging>();
    private readonly IDocumentPersistence _persistence = Substitute.For<IDocumentPersistence>();
    private readonly IMessageBus _bus = Substitute.For<IMessageBus>();

    [Theory]
    [InlineData("Unknown", false)]
    [InlineData("Accepted", true)]
    [InlineData(null, false)]
    public async Task AnUncertainMessage_IsCheckedAgain_AndOnlyThenGoesByEmailWithTheSameCode(string? state, bool conflict)
    {
        var command = HandedOver(state, conflict);
        _persistence.FallBackToEmailAsync(
            command.Scope.WorkshopId, command.LinkId, Hash, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true);

        await CreateSut().Handle(command, CancellationToken.None);

        await _bus.Received(1).PublishAsync(
            Arg.Is<DispatchDocumentWhatsAppMessage>(m => m.Attempt == 2 && m.IsHandedOver), Arg.Any<DeliveryOptions>());
        await _persistence.DidNotReceiveWithAnyArgs().FallBackToEmailAsync(default, default, "", default, default);

        await CreateSut().Handle(command with { Attempt = 2 }, CancellationToken.None);

        await _bus.Received(1).PublishAsync(
            Arg.Is<DispatchDocumentAccessCodeEmailMessage>(m => m.Email == command.Fallback && m.ExpectedAccessCodeHash == Hash),
            Arg.Any<DeliveryOptions>());
        await _messaging.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Fact]
    public async Task WhenANewerCodeReplacedIt_TheOldOneIsNotEmailed()
    {
        var command = HandedOver("Rejected", false);

        await CreateSut().Handle(command, CancellationToken.None);

        await _bus.DidNotReceiveWithAnyArgs().PublishAsync(default(DispatchDocumentAccessCodeEmailMessage)!);
        await _persistence.Received(1).RecordCodeEmailResultAsync(
            command.Scope.WorkshopId, command.LinkId, Hash, false, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenMessagesCannotAnswer_TheMessageIsTriedAgain()
    {
        var command = HandedOver("Accepted", false) with { IsHandedOver = false };
        _messaging.RegisterConsentAsync(command.Consent, Arg.Any<CancellationToken>())
            .Returns<ConsentOutcome>(_ => throw new HttpRequestException("Messages is down"));

        await CreateSut().Handle(command, CancellationToken.None);

        await _bus.Received(1).PublishAsync(
            Arg.Is<DispatchDocumentWhatsAppMessage>(m => m.Attempt == 2 && !m.IsHandedOver), Arg.Any<DeliveryOptions>());
    }

    /// <summary>Messages also refuses a consent that is a few seconds ahead of its clock, so a fresh one gets another try.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(60, true)]
    public async Task ARefusedConsent_NeverSendsTheMessage_AndOnlyAFreshOneIsTriedAgain(int ageInMinutes, bool isFinal)
    {
        var command = HandedOver("Accepted", false) with { IsHandedOver = false };
        command = command with { Consent = command.Consent with { AnsweredAt = DateTimeOffset.UtcNow.AddMinutes(-ageInMinutes) } };
        _messaging.RegisterConsentAsync(command.Consent, Arg.Any<CancellationToken>()).Returns(ConsentOutcome.Rejected);

        await CreateSut().Handle(command, CancellationToken.None);

        await _messaging.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
        await _persistence.Received(isFinal ? 1 : 0).FallBackToEmailAsync(
            command.Scope.WorkshopId, command.LinkId, Hash, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
        await _bus.Received(isFinal ? 0 : 1).PublishAsync(
            Arg.Is<DispatchDocumentWhatsAppMessage>(m => m.Attempt == 2), Arg.Any<DeliveryOptions>());
    }

    private DocumentWhatsAppHandler CreateSut()
    {
        var primitives = Substitute.For<IDocumentAccessCodePrimitives>();
        primitives.EmailRetryDelays.Returns([TimeSpan.FromSeconds(5)]);
        return new DocumentWhatsAppHandler(
            _messaging, _persistence, primitives, _bus, TimeProvider.System, NullLogger<DocumentWhatsAppHandler>.Instance);
    }

    private DispatchDocumentWhatsAppMessage HandedOver(string? state, bool conflict)
    {
        var message = new CustomerMessage
        {
            MessageId = Guid.NewGuid(),
            PhoneNumber = "+919000011111",
            ConsentReference = "consent-1",
            TransactionReference = "job-1",
            TemplateKey = "garage_intake_form",
            Locale = "en-US",
            Revision = 1,
            Category = "AUTHENTICATION",
            RequestedAt = Now,
            ExpiresAt = Now.AddHours(1),
        };
        _messaging.GetStatusAsync(message.MessageId, Arg.Any<CancellationToken>())
            .Returns(state is null ? null : new MessageDeliveryStatus(state, null, 1, conflict));
        return new DispatchDocumentWhatsAppMessage(
            new WorkshopScope(Guid.NewGuid(), Guid.NewGuid(), WorkshopRole.Owner),
            Guid.NewGuid(),
            new CustomerConsent("consent-1", message.TemplateKey, message.PhoneNumber, Now),
            message)
        {
            AccessCodeHash = Hash,
            Fallback = new DocumentAccessCodeEmailMessage("ravi@example.com", "Apex Motors", "123456", Now, "Asia/Kolkata", "en-IN"),
            IsHandedOver = true,
        };
    }
}
