using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Unit.Tests;

public sealed class PushDeliveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AnAttempt_IsOnlyStartedFromPending_AndCountsTowardsTheLimit()
    {
        var delivery = PushDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now);
        Assert.True(delivery.IsDue(Now));

        delivery.StartAttempt(Now);
        Assert.Equal(PushDeliveryStatus.Sending, delivery.Status);
        Assert.Equal(1, delivery.Attempts);
        Assert.False(delivery.IsDue(Now));
        Assert.Throws<InvalidOperationException>(() => delivery.StartAttempt(Now));
    }

    [Fact]
    public void ATransientFailure_WaitsThenGivesUpAtTheLimit()
    {
        var delivery = PushDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now);
        delivery.StartAttempt(Now);
        delivery.RetryLater(maxAttempts: 2, TimeSpan.FromSeconds(30), Now);
        Assert.Equal(PushDeliveryStatus.Pending, delivery.Status);
        Assert.False(delivery.IsDue(Now.AddSeconds(29)));
        Assert.True(delivery.IsDue(Now.AddSeconds(30)));

        delivery.StartAttempt(Now.AddSeconds(30));
        delivery.RetryLater(maxAttempts: 2, TimeSpan.FromSeconds(60), Now.AddSeconds(30));
        Assert.Equal(PushDeliveryStatus.Failed, delivery.Status);
        Assert.Equal("RetriesExhausted", delivery.Outcome);
    }

    [Fact]
    public void AClaimNeverSent_IsReleasedWithoutUsingAnAttempt()
    {
        var delivery = PushDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now);
        delivery.StartAttempt(Now);
        delivery.ReleaseUnattempted(Now);

        Assert.Equal(PushDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(0, delivery.Attempts);
    }

    [Fact]
    public void ANewAlert_IsPendingForPush_UntilPlanned()
    {
        var alert = StaffAlert.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            StaffAlertKind.ApprovalAnswered,
            new StaffAlertDetails(),
            Now);
        Assert.True(alert.PushPending);
        alert.MarkPushPlanned();
        Assert.False(alert.PushPending);
    }
}
