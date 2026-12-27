using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Unit.Tests;

public sealed class JobMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("+919876543210", "+919876543210")]
    [InlineData(" +91 98765-43210 ", "+919876543210")]
    [InlineData("+91 (98765) 43210", "+919876543210")]
    [InlineData("9876543210", "+919876543210")]
    [InlineData("98765-43210", "+919876543210")]
    [InlineData("2027123456", null)]
    [InlineData("919876543210", null)]
    [InlineData("09876543210", null)]
    [InlineData("+91 20 2712 3456", null)]
    [InlineData("+91 98765 4321", null)]
    [InlineData("+91 98765 432101", null)]
    [InlineData("+1 987 654 3210", null)]
    [InlineData("+971 50 123 4567", null)]
    [InlineData("+91 98765 43210 ext 2", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyAnIndianMobile_CanGetAMessage(string? typed, string? expected) =>
        Assert.Equal(expected, ContactNormalization.IndianMobile(typed));

    [Theory]
    [InlineData("9876543210", "+91 98765 43210", "919876543210")]
    [InlineData(" (98765) 43-210 ", "+91 98765 43210", "919876543210")]
    [InlineData("+91 9876543210", "+91 9876543210", "919876543210")]
    [InlineData("+65 8123 4567", "+65 8123 4567", "6581234567")]
    [InlineData("+9876543210", "+9876543210", "9876543210")]
    [InlineData("020 2712 3456", "020 2712 3456", "02027123456")]
    [InlineData("98765 43210 home", "98765 43210 home", "9876543210")]
    public void TenDigitsOfAMobile_AreSavedWithTheCountryCode(string typed, string saved, string searched)
    {
        var customer = Customer.Create(Guid.NewGuid(), "Ravi", typed, Now).Value;
        Assert.Equal((saved, searched), (customer.Phone, customer.PhoneNormalized));

        customer.Update("Ravi", "+1 900 001 1111", Now);
        customer.Update("Ravi", typed, Now);
        Assert.Equal((saved, searched), (customer.Phone, customer.PhoneNormalized));
    }

    [Fact]
    public void DeliveryNews_MovesForwardOnly_AndStopsWhenRead()
    {
        var message = Queued();
        message.ApplyDelivery(JobMessageStatus.Sent, null, 3, Now);
        Assert.Equal(JobMessageStatus.Sent, message.Status);
        Assert.NotNull(message.NextActionAt);

        message.ApplyDelivery(JobMessageStatus.Failed, "Old", 2, Now);
        message.ApplyDelivery(null, null, 5, Now);
        message.ApplyDelivery(JobMessageStatus.Failed, "OlderThanNoNews", 4, Now);
        Assert.Equal((JobMessageStatus.Sent, 5L), (message.Status, message.DeliveryVersion));

        message.ApplyDelivery(JobMessageStatus.Delivered, null, 6, Now);
        message.ApplyDelivery(JobMessageStatus.Failed, "TooLate", 7, Now);
        message.ApplyDelivery(JobMessageStatus.Unconfirmed, null, 8, Now);
        Assert.Equal(JobMessageStatus.Delivered, message.Status);
        Assert.NotNull(message.NextActionAt);

        message.ApplyDelivery(JobMessageStatus.Read, null, 9, Now);
        Assert.Equal(JobMessageStatus.Read, message.Status);
        Assert.Null(message.NextActionAt);
    }

    [Fact]
    public void AnUnclearResult_IsFollowed_UntilThereIsAClearOne()
    {
        var message = Queued();
        message.ApplyDelivery(JobMessageStatus.Sent, null, 3, Now);
        message.ApplyDelivery(JobMessageStatus.Unconfirmed, null, 5, Now);
        message.ApplyDelivery(JobMessageStatus.Failed, "Old", 4, Now);
        message.ApplyDelivery(JobMessageStatus.Failed, "SameVersion", 5, Now);
        Assert.Equal(JobMessageStatus.Unconfirmed, message.Status);
        Assert.NotNull(message.NextActionAt);

        message.ApplyDelivery(JobMessageStatus.Sent, null, 6, Now);
        Assert.Equal(JobMessageStatus.Sent, message.Status);
    }

    [Fact]
    public void OnlyARepeatedClaim_MeansAnEarlierAttemptMayHaveLeft()
    {
        var message = Waiting();
        message.Claim(Now);
        Assert.False(message.MayHaveLeft);
        message.Claim(Now);
        Assert.True(message.MayHaveLeft);
    }

    [Fact]
    public void AnAttemptHeldBack_DoesNotCountAsOneThatMayHaveLeft()
    {
        var message = Waiting();
        message.Claim(Now);
        message.HoldBack(Now);
        Assert.Equal(Now.AddMinutes(1), message.NextActionAt);
        message.Claim(Now);
        Assert.False(message.MayHaveLeft);

        // Each claim keeps its own number, so a late result of an earlier one is recognised.
        Assert.Equal(2, message.Attempts);

        // An earlier attempt that may have left is not forgotten.
        message.Claim(Now);
        message.HoldBack(Now);
        message.Claim(Now);
        Assert.True(message.MayHaveLeft);
    }

    [Fact]
    public void AMessageCanBeStopped_OnlyWhileItIsCertainThatItHasNotLeft()
    {
        var message = Waiting(TimeSpan.FromMinutes(5));
        Assert.Equal(Now.AddMinutes(5), message.NextActionAt);
        Assert.Equal(Now.AddMinutes(5) + JobMessage.SendWindow, message.ExpiresAt);
        message.Claim(Now);
        Assert.False(message.Stop(JobMessage.StoppedByStaff, Now));
        message.HoldBack(Now);
        Assert.True(message.Stop(JobMessage.StoppedByStaff, Now));
        Assert.Equal((JobMessageStatus.Failed, true), (message.Status, message.IsStoppedByStaff));
        Assert.Null(message.NextActionAt);
        Assert.False(Queued().Stop(JobMessage.Replaced, Now));
    }

    [Fact]
    public void ACustomersAnswer_KeepsItsReference_UntilItOrTheNumberChanges()
    {
        var staff = Guid.NewGuid();
        var customer = Customer.Create(Guid.NewGuid(), "Ravi", "98765 43210", Now).Value;
        Assert.Null(customer.MessagesAllowed);
        customer.AnswerMessages(true, "v1", staff, Now);
        var first = customer.MessagesAnswerId;
        Assert.NotNull(first);
        Assert.Equal((Now, staff), (customer.MessagesAnsweredAt, customer.MessagesAnsweredBy));

        customer.AnswerMessages(true, "v1", Guid.NewGuid(), Now.AddYears(5));
        customer.AnswerMessages(true, null, Guid.NewGuid(), Now.AddYears(5));
        customer.AnswerMessages(null, "v2", staff, Now.AddYears(5));
        Assert.False(customer.Update("Ravi K", "+91 98765-43210", Now.AddYears(5)).IsError);
        Assert.Equal((first, Now), (customer.MessagesAnswerId, customer.MessagesAnsweredAt));

        Assert.False(customer.Update("Ravi K", "98765 43211", Now).IsError);
        Assert.Null(customer.MessagesAllowed);
        Assert.Null(customer.MessagesAnswerId);
        Assert.Null(customer.MessagesNotice);
        customer.AnswerMessages(true, "v1", staff, Now);
        Assert.NotEqual(first, customer.MessagesAnswerId);
    }

    [Fact]
    public void TheSameAnswer_SavedUnderANewWording_IsANewAnswer()
    {
        var customer = Customer.Create(Guid.NewGuid(), "Ravi", "98765 43210", Now).Value;
        customer.AnswerMessages(true, "v1", Guid.NewGuid(), Now);
        var first = customer.MessagesAnswerId;

        customer.AnswerMessages(true, "v2", Guid.NewGuid(), Now.AddDays(1));

        Assert.NotEqual(first, customer.MessagesAnswerId);
        Assert.Equal(("v2", Now.AddDays(1)), (customer.MessagesNotice, customer.MessagesAnsweredAt));
    }

    [Fact]
    public void AFailure_KeepsAShortReason_AndEndsTheMessage()
    {
        var message = Queued();
        message.ApplyDelivery(JobMessageStatus.Failed, new string('x', 200), 1, Now);
        Assert.Equal(JobMessageStatus.Failed, message.Status);
        Assert.Equal(JobMessage.OutcomeMaxLength, message.Outcome!.Length);
        Assert.Null(message.NextActionAt);
    }

    [Fact]
    public void Retries_SlowDown_AndTheStatusIsNotReadForEver()
    {
        var message = Queued();
        message.Claim(Now);
        message.RetryLater(Now);
        Assert.Equal(Now.AddSeconds(5), message.NextActionAt);
        message.Claim(Now);
        message.RetryLater(Now);
        Assert.Equal(Now.AddSeconds(15), message.NextActionAt);

        message.RetryLater(message.ExpiresAt + JobMessage.StatusWindow);
        Assert.Null(message.NextActionAt);
    }

    private static JobMessage Queued()
    {
        var message = Waiting();
        message.Claim(Now);
        message.MarkQueued(Now);
        Assert.Equal(JobMessageStatus.Queued, message.Status);
        return message;
    }

    private static JobMessage Waiting(TimeSpan wait = default)
    {
        var content = new JobMessageContent("garage_job_received", "en-US", 1, "UTILITY");
        return JobMessage.Create(
            new JobMessageInput(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), JobMessageKind.JobReceived, "+919876543210", content, Guid.NewGuid())
            {
                Consent = new JobMessageConsent(Guid.NewGuid(), Now, "v1"),
                Wait = wait,
            },
            Now);
    }
}
