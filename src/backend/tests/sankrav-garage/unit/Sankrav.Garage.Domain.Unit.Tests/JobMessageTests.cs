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

    private static JobMessage Waiting()
    {
        var content = new JobMessageContent("garage_job_received", "en-US", 1, "UTILITY");
        return JobMessage.Create(
            new JobMessageInput(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), JobMessageKind.JobReceived, "+919876543210", content, Guid.NewGuid()),
            Now);
    }
}
