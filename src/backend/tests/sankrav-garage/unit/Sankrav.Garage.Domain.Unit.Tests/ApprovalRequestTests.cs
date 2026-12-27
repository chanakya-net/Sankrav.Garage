using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Domain.Unit.Tests;

public sealed class ApprovalRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FifthWrongTry_LocksAWaitingRequest_ButAnAnsweredOneKeepsItsAnswer()
    {
        var waiting = NewRequest();
        var answered = NewRequest();
        answered.Answer(ApprovalDecision.PartlyApproved, Now);

        for (var i = 1; i < ApprovalRequest.MaxIdentityFailures; i++)
        {
            Assert.False(waiting.RecordFailedIdentityCheck(Now));
            Assert.False(answered.RecordFailedIdentityCheck(Now));
        }

        Assert.True(waiting.RecordFailedIdentityCheck(Now));
        Assert.True(answered.RecordFailedIdentityCheck(Now));
        Assert.Equal(ApprovalRequestStatus.Locked, waiting.Status);
        Assert.Equal(ApprovalRequestStatus.PartlyApproved, answered.Status);
        Assert.NotNull(answered.LockedAt);
        Assert.False(waiting.IsOpen(Now));
    }

    [Fact]
    public void PassedCheckOnAnAnsweredRequest_DoesNotReopenIt()
    {
        var answered = NewRequest();
        answered.Answer(ApprovalDecision.Approved, Now);
        Assert.False(answered.RecordOpened(Now));
        Assert.Equal(ApprovalRequestStatus.Approved, answered.Status);
        Assert.Null(answered.FirstOpenedAt);
    }

    [Fact]
    public void Resend_GoesToTheNewEmail_AndNeverClearsTheContactFlag()
    {
        var request = NewRequest(senderChangedContact: true);
        request.Resend(new ApprovalResendInput("new-token", "new-identity", "new.person@gmail.com", 3, false), Now.AddHours(1));
        Assert.Equal("new.person@gmail.com", request.RecipientEmail);
        Assert.Equal("n•••@g•••.com", request.RecipientEmailMasked);
        Assert.True(request.SenderChangedContact);
        Assert.Equal("new-token", request.TokenHash);
        Assert.Equal(DocumentCodeEmailStatus.Queued, request.EmailStatus);
    }

    [Fact]
    public void StaleQueuedEmail_IsFailedOnlyWhenWaitingAndOlderThanTheCutoff()
    {
        var request = NewRequest();
        Assert.False(request.MarkStaleQueuedEmailFailed(Now.AddMinutes(-1)));
        Assert.True(request.MarkStaleQueuedEmailFailed(Now.AddMinutes(1)));
        Assert.Equal(DocumentCodeEmailStatus.Failed, request.EmailStatus);

        var answered = NewRequest();
        answered.Answer(ApprovalDecision.Approved, Now);
        Assert.False(answered.MarkStaleQueuedEmailFailed(Now.AddMinutes(30)));
    }

    [Fact]
    public void EmailFailure_IsRecordedOnlyOnce_EvenWhenTheWorkerReportsAfterTheStaleSweep()
    {
        var request = NewRequest();
        Assert.True(request.MarkStaleQueuedEmailFailed(Now.AddMinutes(30)));

        // The worker's late failure finds the email already failed: nothing new to record or alert.
        Assert.False(request.RecordEmailResult(succeeded: false));
        Assert.Equal(DocumentCodeEmailStatus.Failed, request.EmailStatus);

        // A late success is still true news and shows as sent, without an alert.
        Assert.False(request.RecordEmailResult(succeeded: true));
        Assert.Equal(DocumentCodeEmailStatus.Sent, request.EmailStatus);

        var queued = NewRequest();
        Assert.True(queued.RecordEmailResult(succeeded: false));
        Assert.Equal(DocumentCodeEmailStatus.Failed, queued.EmailStatus);
    }

    [Fact]
    public void ALinkSentByWhatsApp_FallsBackToEmail_OnlyWhileItIsStillTheCurrentLink()
    {
        var request = NewRequest();
        Assert.False(request.IsSentByMessage);
        Assert.False(request.FallBackToEmail("token", Now));

        request.Resend(Link("token-2", "ravi@gmail.com"), Now);
        Assert.Equal((true, "+91 •••••• 3210"), (request.IsSentByMessage, request.RecipientEmailMasked));
        Assert.False(request.FallBackToEmail("token", Now));
        Assert.True(request.FallBackToEmail("token-2", Now));
        Assert.Equal((false, "r•••@g•••.com"), (request.IsSentByMessage, request.RecipientEmailMasked));

        request.Resend(Link("token-3", ""), Now);
        Assert.False(request.FallBackToEmail("token-3", Now));
        request.Resend(Link("token-4", "ravi@gmail.com"), Now);
        request.Answer(ApprovalDecision.Approved, Now);
        Assert.False(request.FallBackToEmail("token-4", Now));
    }

    [Fact]
    public void AWhatsAppMessageCanFailAfterItWasTaken_AnEmailCannot()
    {
        var request = NewRequest();
        request.RecordEmailResult(succeeded: true);
        Assert.False(request.RecordEmailResult(succeeded: false));
        Assert.Equal(DocumentCodeEmailStatus.Sent, request.EmailStatus);

        request.Resend(Link("token-2", ""), Now);
        request.RecordEmailResult(succeeded: true);
        Assert.True(request.RecordEmailResult(succeeded: false));
        Assert.Equal(DocumentCodeEmailStatus.Failed, request.EmailStatus);
    }

    private static ApprovalResendInput Link(string token, string email) =>
        new(token, "identity", email, 3, false) { MessagePhone = "+919876543210" };

    private static ApprovalRequest NewRequest(bool senderChangedContact = false) =>
        ApprovalRequest.Create(
            new ApprovalRequestCreateInput(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "token",
                "ravi@gmail.com",
                "identity",
                Guid.NewGuid(),
                3,
                "en-IN",
                100_000,
                senderChangedContact),
            Now);
}
