using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Domain.Unit.Tests;

public sealed class JobDomainTests
{
    // 10:00 in Asia/Kolkata on a Monday.
    private static readonly DateTimeOffset Monday = new(2026, 12, 14, 4, 30, 0, TimeSpan.Zero);
    private static readonly Guid WorkshopId = Guid.NewGuid();
    private static readonly JobActor Adviser = new(Guid.NewGuid(), WorkshopRole.Adviser);

    private static readonly (JobWorkStatus From, JobWorkStatus To, WorkshopRole[] Roles)[] ExpectedMoves =
    [
        (JobWorkStatus.Draft, JobWorkStatus.Open, [WorkshopRole.Owner, WorkshopRole.Manager, WorkshopRole.Adviser]),
        (JobWorkStatus.Open, JobWorkStatus.InProgress, Enum.GetValues<WorkshopRole>()),
        (JobWorkStatus.InProgress, JobWorkStatus.WorkComplete, Enum.GetValues<WorkshopRole>()),
        (JobWorkStatus.WorkComplete, JobWorkStatus.InProgress, [WorkshopRole.Owner, WorkshopRole.Manager]),
        (JobWorkStatus.Draft, JobWorkStatus.Cancelled, [WorkshopRole.Owner, WorkshopRole.Manager, WorkshopRole.Adviser]),
        (JobWorkStatus.Open, JobWorkStatus.Cancelled, [WorkshopRole.Owner, WorkshopRole.Manager, WorkshopRole.Adviser]),
        (JobWorkStatus.InProgress, JobWorkStatus.Cancelled, [WorkshopRole.Owner, WorkshopRole.Manager]),
    ];

    public static TheoryData<JobWorkStatus, JobWorkStatus, WorkshopRole> EveryMove()
    {
        var data = new TheoryData<JobWorkStatus, JobWorkStatus, WorkshopRole>();
        foreach (var from in Enum.GetValues<JobWorkStatus>())
        {
            foreach (var to in Enum.GetValues<JobWorkStatus>().Where(to => to != from))
            {
                foreach (var role in Enum.GetValues<WorkshopRole>())
                {
                    data.Add(from, to, role);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryMove))]
    public void StatusRules_AllowExactlyTheDesignedMovesAndRoles(JobWorkStatus from, JobWorkStatus to, WorkshopRole role)
    {
        var expected = ExpectedMoves.FirstOrDefault(m => m.From == from && m.To == to);
        var result = JobStatusRules.CheckMove(from, to, role);

        if (expected.Roles is null)
        {
            Assert.True(result.IsError);
            Assert.Equal(GarageErrors.Job.InvalidStatusMove.Code, result.FirstError.Code);
        }
        else if (expected.Roles.Contains(role))
        {
            Assert.False(result.IsError);
            Assert.Contains(to, JobStatusRules.AllowedTargets(from, role));
        }
        else
        {
            Assert.True(result.IsError);
            Assert.Equal(GarageErrors.Job.StatusMoveForbidden.Code, result.FirstError.Code);
            Assert.DoesNotContain(to, JobStatusRules.AllowedTargets(from, role));
        }
    }

    [Fact]
    public void StatusRules_TableMatchesDesignAndDeliveryWaitsForStageFive()
    {
        Assert.Equal(ExpectedMoves.Length, JobStatusRules.Moves.Count);
        Assert.True(JobStatusRules.CheckMove(JobWorkStatus.WorkComplete, JobWorkStatus.Delivered, WorkshopRole.Owner).IsError);
    }

    [Fact]
    public void Open_SnapshotsCustomerAndVehicleAndStartsAtRevisionOne()
    {
        var opened = OpenJob(out var customer, out _);

        Assert.Equal(1, opened.Job.Revision);
        Assert.Equal(JobWorkStatus.Open, opened.Job.WorkStatus);
        Assert.Equal(JobMode.Standalone, opened.Job.Mode);
        Assert.Equal("1042", opened.Job.JobNumber);
        Assert.Equal(JobEventKind.Opened, opened.Event.Kind);
        Assert.Equal(Adviser.MemberId, opened.Event.MemberId);
        Assert.Equal(Monday, opened.Event.At);
        Assert.Equal(48_200, opened.Intake.OdometerKm);
        Assert.Equal("Joint family complaint", opened.Intake.Complaint);

        // Editing the customer later never rewrites the job's intake snapshot.
        customer.Update("Renamed Person", "+91 99999 00000", Monday.AddDays(1));
        Assert.Equal("Asha Rao", opened.Job.CustomerNameAtIntake);
        Assert.Equal("MH 12 AB 1234", opened.Job.RegistrationAtIntake);
        Assert.Equal("MH12AB1234", opened.Job.RegistrationNormalizedAtIntake);
    }

    [Fact]
    public void Open_RefusesVehicleOfAnotherCustomerAndOutOfRangeIntake()
    {
        var owner = Customer.Create(WorkshopId, "Owner", "98765", Monday).Value;
        var other = Customer.Create(WorkshopId, "Other", "98765", Monday).Value;
        var vehicle = Vehicle.Create(WorkshopId, owner.Id, "KA01AA0001", null, Monday).Value;

        var wrongOwner = Job.Open(Input(other, vehicle, JobIntakeDetails.Empty), Monday);
        Assert.Equal(GarageErrors.Job.VehicleNotOwnedByCustomer.Code, wrongOwner.FirstError.Code);

        var badFuel = Job.Open(Input(owner, vehicle, JobIntakeDetails.Empty with { FuelLevel = 9 }), Monday);
        Assert.Equal(GarageErrors.Job.InvalidIntake.Code, badFuel.FirstError.Code);
    }

    [Fact]
    public void RevisionedChanges_RefuseStaleRevisionAndRaiseRevisionOnlyWhenSomethingChanged()
    {
        var opened = OpenJob(out _, out _);
        var job = opened.Job;
        var later = Monday.AddHours(2);

        var stale = job.ChangeStatus(0, JobWorkStatus.InProgress, JobDelayReason.None, Adviser, later);
        Assert.Equal(GarageErrors.Job.RevisionConflict.Code, stale.FirstError.Code);
        Assert.Equal(1, job.Revision);

        var noop = job.ChangeIntake(1, opened.Intake, opened.Intake.Details, null, Adviser, later);
        Assert.Null(noop.Value.Event);
        Assert.Equal(1, job.Revision);

        var changed = job.ChangeIntake(
            1,
            opened.Intake,
            opened.Intake.Details with { Complaint = "  Brakes squeal  " },
            new DateOnly(2026, 12, 18),
            Adviser,
            later);
        Assert.Equal(2, job.Revision);
        var change = Assert.Single(changed.Value.Event!.Changes, c => c.Field == "complaint");
        Assert.Equal("Brakes squeal", change.To);
        Assert.Contains(changed.Value.Event!.Changes, c => c.Field == "expectedHandover" && c.To == "2026-12-18");

        var staleIntake = job.ChangeIntake(1, opened.Intake, JobIntakeDetails.Empty, null, Adviser, later);
        Assert.Equal(GarageErrors.Job.RevisionConflict.Code, staleIntake.FirstError.Code);

        var staleAssign = job.Assign(1, Guid.NewGuid(), Adviser, later);
        Assert.Equal(GarageErrors.Job.RevisionConflict.Code, staleAssign.FirstError.Code);
    }

    [Fact]
    public void DelayReason_IsShownNextToStatusAndClearedWhenClosed()
    {
        var job = OpenJob(out _, out _).Job;
        var mechanic = new JobActor(Guid.NewGuid(), WorkshopRole.Mechanic);

        job.ChangeStatus(1, JobWorkStatus.InProgress, JobDelayReason.None, mechanic, Monday.AddHours(1));
        var waiting = job.ChangeStatus(2, JobWorkStatus.InProgress, JobDelayReason.WaitingForParts, mechanic, Monday.AddHours(2));
        Assert.Equal(JobEventKind.DelayReasonChanged, waiting.Value.Event!.Kind);
        Assert.Equal(JobWorkStatus.InProgress, job.WorkStatus);
        Assert.Equal(JobDelayReason.WaitingForParts, job.DelayReason);

        var kept = job.ChangeStatus(3, JobWorkStatus.InProgress, null, mechanic, Monday.AddHours(2));
        Assert.Null(kept.Value.Event);
        Assert.Equal(JobDelayReason.WaitingForParts, job.DelayReason);

        var mechanicCancel = job.ChangeStatus(3, JobWorkStatus.Cancelled, JobDelayReason.None, mechanic, Monday.AddHours(3));
        Assert.Equal(GarageErrors.Job.StatusMoveForbidden.Code, mechanicCancel.FirstError.Code);
        Assert.Equal(3, job.Revision);

        var manager = new JobActor(Guid.NewGuid(), WorkshopRole.Manager);
        job.ChangeStatus(3, JobWorkStatus.Cancelled, JobDelayReason.WaitingForParts, manager, Monday.AddHours(4));
        Assert.True(job.IsClosed);
        Assert.Equal(JobDelayReason.None, job.DelayReason);
        Assert.Equal(Monday.AddHours(4), job.ClosedAt);

        var afterClose = job.Assign(4, manager.MemberId, manager, Monday.AddHours(5));
        Assert.Equal(GarageErrors.Job.Closed.Code, afterClose.FirstError.Code);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(7, false)]
    public void JobStaysOpenAcrossThreeMidnights_AndAgeingFollowsTheSetting(int ageingAfterDays, bool expectAgeing)
    {
        var job = OpenJob(out _, out _).Job;
        var number = job.JobNumber;

        // Three midnights later in the workshop's time zone, plus an hour.
        var thursday = Monday.AddDays(3).AddHours(1);

        Assert.Equal(JobWorkStatus.Open, job.WorkStatus);
        Assert.Equal(number, job.JobNumber);
        Assert.Equal(Monday, job.OpenedAt);
        Assert.Equal(3, Job.DaysOpen(job.OpenedAt, thursday));
        Assert.Equal(expectAgeing, job.IsAgeing(thursday, ageingAfterDays));
    }

    [Fact]
    public void ClosedJobsNeverAge()
    {
        var job = OpenJob(out _, out _).Job;
        job.ChangeStatus(1, JobWorkStatus.Cancelled, JobDelayReason.None, Adviser, Monday.AddHours(1));
        Assert.False(job.IsAgeing(Monday.AddDays(30), 3));
    }

    [Fact]
    public void Notes_NeedPhoneMadeIdAndRecogniseRetries()
    {
        var job = OpenJob(out _, out _).Job;
        var noteId = Guid.NewGuid();

        Assert.True(JobNote.Create(Guid.Empty, job, "Body", Adviser.MemberId, Monday).IsError);
        Assert.True(JobNote.Create(noteId, job, "   ", Adviser.MemberId, Monday).IsError);
        Assert.True(JobNote.Create(noteId, job, new string('x', JobNote.BodyMaxLength + 1), Adviser.MemberId, Monday).IsError);

        var note = JobNote.Create(noteId, job, "  Customer will call back  ", Adviser.MemberId, Monday).Value;
        Assert.Equal("Customer will call back", note.Body);
        Assert.True(note.HasSameContent(job.Id, "Customer will call back ", Adviser.MemberId));
        Assert.False(note.HasSameContent(job.Id, "Different", Adviser.MemberId));
        Assert.Equal(1, job.Revision);
    }

    [Fact]
    public void CustomersAndVehicles_NormaliseForSearchAndKeepTypedForm()
    {
        var first = Customer.Create(WorkshopId, " Asha ", "+91 98765-43210", Monday).Value;
        var second = Customer.Create(WorkshopId, "Ravi", "098765 43210", Monday).Value;
        Assert.Equal("919876543210", first.PhoneNormalized);
        Assert.NotEqual(first.Id, second.Id);

        Assert.True(Customer.Create(WorkshopId, "", "123", Monday).IsError);
        Assert.True(Customer.Create(WorkshopId, "Name", "no digits", Monday).IsError);

        var vehicle = Vehicle.Create(WorkshopId, first.Id, " mh-12 ab 1234 ", " Swift ", Monday).Value;
        Assert.Equal("MH-12 AB 1234", vehicle.RegistrationNumber);
        Assert.Equal("MH12AB1234", vehicle.RegistrationNormalized);
        Assert.Equal("Swift", vehicle.MakeModel);
        Assert.True(Vehicle.Create(WorkshopId, first.Id, " -- ", null, Monday).IsError);

        var moved = vehicle.Update(second.Id, vehicle.RegistrationNumber, null, Monday.AddDays(1));
        Assert.False(moved.IsError);
        Assert.Equal(second.Id, vehicle.CustomerId);
        Assert.Null(vehicle.MakeModel);
        Assert.Equal("MH12AB1234", ContactNormalization.NormalizeRegistration("mh 12-ab 1234"));
        Assert.Equal("KL 07 AB 1234", ContactNormalization.FormatRegistration("  kl 07   ab 1234 "));
        Assert.False(vehicle.Update(second.Id, "tn22az1009", null, Monday.AddDays(2)).IsError);
        Assert.Equal("TN22AZ1009", vehicle.RegistrationNumber);
    }

    [Fact]
    public void WorkshopAgeingSetting_DefaultsAndValidates()
    {
        var workshop = Workshop.Create(Guid.NewGuid(), new WorkshopProfileInput("Apex", "999", "Road"), Monday).Value;
        Assert.Equal(Workshop.DefaultJobAgeingDays, workshop.JobAgeingDays);

        Assert.False(workshop.UpdateProfile(new WorkshopProfileInput("Apex", "999", "Road", JobAgeingDays: 3), Monday).IsError);
        Assert.Equal(3, workshop.JobAgeingDays);
        Assert.True(workshop.UpdateProfile(new WorkshopProfileInput("Apex", "999", "Road", JobAgeingDays: 0), Monday).IsError);
    }

    private static OpenedJob OpenJob(out Customer customer, out Vehicle vehicle)
    {
        customer = Customer.Create(WorkshopId, "Asha Rao", "+91 98765 43210", Monday).Value;
        vehicle = Vehicle.Create(WorkshopId, customer.Id, "MH 12 AB 1234", "Swift", Monday).Value;
        var intake = new JobIntakeDetails(48_200, 4, " Joint family complaint ", "Service", null, "Scratch on bumper");
        return Job.Open(Input(customer, vehicle, intake), Monday).Value;
    }

    private static JobOpenInput Input(Customer customer, Vehicle vehicle, JobIntakeDetails intake) =>
        new(Guid.NewGuid(), "1042", customer, vehicle, intake, null, null, Adviser);
}
