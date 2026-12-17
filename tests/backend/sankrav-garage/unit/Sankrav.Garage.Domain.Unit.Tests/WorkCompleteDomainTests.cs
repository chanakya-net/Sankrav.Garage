using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Domain.Unit.Tests;

/// <summary>Work complete by status alone behaves like completing: no delay survives it, and reopening may clear one.</summary>
public sealed class WorkCompleteDomainTests
{
    private static readonly DateTimeOffset Thursday = new(2026, 12, 17, 4, 30, 0, TimeSpan.Zero);
    private static readonly Guid WorkshopId = Guid.NewGuid();
    private static readonly JobActor Mechanic = new(Guid.NewGuid(), WorkshopRole.Mechanic);
    private static readonly JobActor Manager = new(Guid.NewGuid(), WorkshopRole.Manager);

    [Fact]
    public void StatusOnlyWorkComplete_ClearsAStaleDelay()
    {
        var job = DelayedJob();

        var done = job.ChangeStatus(job.Revision, JobWorkStatus.WorkComplete, null, Mechanic, Thursday.AddHours(3));

        Assert.False(done.IsError);
        Assert.Equal(JobWorkStatus.WorkComplete, job.WorkStatus);
        Assert.Equal(JobDelayReason.None, job.DelayReason);
        Assert.Contains(done.Value.Event!.Changes, c => c.Field == "delayReason" && c.To == nameof(JobDelayReason.None));
    }

    [Fact]
    public void WorkComplete_RefusesANewDelay_ButAcceptsNone()
    {
        var job = DelayedJob();
        var revision = job.Revision;

        var refused = job.ChangeStatus(revision, JobWorkStatus.WorkComplete, JobDelayReason.WaitingForParts, Mechanic, Thursday);
        Assert.Equal(GarageErrors.Job.InvalidStatusMove.Code, refused.FirstError.Code);
        Assert.Equal(JobWorkStatus.InProgress, job.WorkStatus);
        Assert.Equal(revision, job.Revision);

        var accepted = job.ChangeStatus(revision, JobWorkStatus.WorkComplete, JobDelayReason.None, Mechanic, Thursday);
        Assert.False(accepted.IsError);
        Assert.Equal(JobDelayReason.None, job.DelayReason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(JobDelayReason.None)]
    public void ManagerReopening_AcceptsNoDelayOrNone(JobDelayReason? delay)
    {
        var job = DelayedJob();
        job.ChangeStatus(job.Revision, JobWorkStatus.WorkComplete, null, Mechanic, Thursday);

        var reopened = job.ChangeStatus(job.Revision, JobWorkStatus.InProgress, delay, Manager, Thursday.AddHours(1));

        Assert.False(reopened.IsError);
        Assert.Equal(JobWorkStatus.InProgress, job.WorkStatus);
        Assert.Equal(JobDelayReason.None, job.DelayReason);
        Assert.Null(job.CompletedAt);
    }

    [Fact]
    public void Deliver_NullKeepsTheBill_BlankOrDifferentMustMatchWhatIsSaved()
    {
        var billed = CompletedJob("INV-77");
        Assert.Equal(GarageErrors.Job.Closed.Code, billed.Deliver(billed.Revision, string.Empty, Manager, Thursday).FirstError.Code);
        Assert.Equal(GarageErrors.Job.Closed.Code, billed.Deliver(billed.Revision, "INV-78", Manager, Thursday).FirstError.Code);
        Assert.False(billed.Deliver(billed.Revision, null, Manager, Thursday).IsError);
        Assert.Equal("INV-77", billed.ExternalBillNumber);

        var unbilled = CompletedJob(null);
        Assert.False(unbilled.Deliver(unbilled.Revision, string.Empty, Manager, Thursday).IsError);
        Assert.Null(unbilled.ExternalBillNumber);
    }

    [Fact]
    public void Deliver_AfterStatusOnlyWorkComplete_NeedsACompletion()
    {
        var job = DelayedJob();
        job.ChangeStatus(job.Revision, JobWorkStatus.WorkComplete, null, Mechanic, Thursday);

        var delivered = job.Deliver(job.Revision, null, Manager, Thursday);

        Assert.Equal(GarageErrors.Completion.NotCompleted.Code, delivered.FirstError.Code);
    }

    private static Job DelayedJob()
    {
        var job = OpenJob();
        job.ChangeStatus(1, JobWorkStatus.InProgress, null, Mechanic, Thursday);
        job.ChangeStatus(2, JobWorkStatus.InProgress, JobDelayReason.WaitingForParts, Mechanic, Thursday.AddHours(1));
        Assert.Equal(JobDelayReason.WaitingForParts, job.DelayReason);
        return job;
    }

    private static Job CompletedJob(string? bill)
    {
        var job = OpenJob();
        job.ChangeStatus(1, JobWorkStatus.InProgress, null, Mechanic, Thursday);
        Assert.False(job.Complete(job.Revision, null, bill, Manager, Thursday.AddHours(1)).IsError);
        return job;
    }

    private static Job OpenJob()
    {
        var customer = Customer.Create(WorkshopId, "Asha Rao", "+91 98765 43210", Thursday).Value;
        var vehicle = Vehicle.Create(WorkshopId, customer.Id, "MH 12 AB 1234", "Swift", Thursday).Value;
        var intake = new JobIntakeDetails(48_200, 4, "Noise", "Service", null, null);
        var input = new JobOpenInput(Guid.NewGuid(), "1042", customer, vehicle, intake, null, null, Manager);
        return Job.Open(input, Thursday).Value.Job;
    }
}
