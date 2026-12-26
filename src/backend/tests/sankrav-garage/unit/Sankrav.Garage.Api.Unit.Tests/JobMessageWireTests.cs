using MessageBridge.Contracts.V2;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Messages;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class JobMessageWireTests
{
    /// <summary>A conflict never becomes a failure, because staff may send a failed message again.</summary>
    [Theory]
    [InlineData("Accepted", false, JobMessageStatus.Sent)]
    [InlineData("Pending", false, null)]
    [InlineData("Failed", false, JobMessageStatus.Failed)]
    [InlineData("Expired", false, JobMessageStatus.Failed)]
    [InlineData("Rejected", false, JobMessageStatus.Failed)]
    [InlineData("Unknown", false, JobMessageStatus.Unconfirmed)]
    [InlineData("Unknown", true, JobMessageStatus.Unconfirmed)]
    [InlineData("Failed", true, JobMessageStatus.Unconfirmed)]
    [InlineData("Accepted", true, JobMessageStatus.Unconfirmed)]
    [InlineData("Delivered", true, JobMessageStatus.Delivered)]
    [InlineData("Read", true, JobMessageStatus.Read)]
    public void AReportedState_IsReadCarefully(string state, bool conflict, JobMessageStatus? expected) =>
        Assert.Equal(expected, MessageDelivery.ToStatus(new MessageDeliveryStatus(state, null, 1, conflict)));

    /// <summary>Messages refuses an invalid command for good, so the composed message must pass its own check.</summary>
    [Fact]
    public void ASavedMessage_PassesTheCheckOfMessages()
    {
        var now = DateTimeOffset.UtcNow;
        var template = new MessageTemplate("garage_job_received", "en-US", "Text", 1, "UTILITY")
        {
            Body = [new("1", "Text", 64), new("2", "Text", 64), new("3", "Text", 64), new("4", "Text", 64)],
        };
        var content = JobMessageComposer.Compose(
            JobMessageKind.JobReceived,
            [template],
            new JobMessageFacts("Apex Motors", "+91 98765 43210", "MH12AB1234", "1042"))!;
        var message = JobMessage.Create(
            new JobMessageInput(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), JobMessageKind.JobReceived, "+919876543210", content, Guid.NewGuid())
            {
                Consent = new JobMessageConsent(Guid.NewGuid(), now, "notice-v1"),
            },
            now);

        var command = SankravMessaging.ToCommand(JobMessageDispatcher.ToCustomerMessage(message), "sankrav-garage");

        Assert.True(UtilityWire.Valid(command, now));
        var update = SankravMessaging.ToUpdate(JobMessageDispatcher.ToConsent(message), "notice-v1");
        Assert.Equal(
            (command.ConsentRef, command.TemplateId, command.TenantId, command.PhoneNumber),
            (update.Reference, update.Purpose, update.Tenant, update.Recipient));
        Assert.True(UtilityWire.ValidId(update.EventId));
        Assert.Equal(message.DispatchId.ToString("D"), Guid.Parse(command.MessageId).ToString("D"));
    }
}
