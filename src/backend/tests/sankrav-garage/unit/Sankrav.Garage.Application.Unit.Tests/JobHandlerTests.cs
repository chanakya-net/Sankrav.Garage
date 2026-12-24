using ErrorOr;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Customers.Abstractions;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Customers.Handlers;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Handlers;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class JobHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 11, 0, 0, TimeSpan.Zero);
    private readonly IJobPersistence _jobs = Substitute.For<IJobPersistence>();
    private readonly ICustomerPersistence _customers = Substitute.For<ICustomerPersistence>();
    private readonly ICurrentStaffContext _staff = Substitute.For<ICurrentStaffContext>();
    private readonly TimeProvider _time = new FixedTimeProvider(Now);
    private readonly Guid _workshopId = Guid.NewGuid();
    private readonly Guid _memberId = Guid.NewGuid();

    public JobHandlerTests()
    {
        _staff.IsAuthenticated.Returns(true);
        _staff.WorkshopId.Returns(_workshopId);
        _staff.MemberId.Returns(_memberId);
        _staff.WorkshopRole.Returns(WorkshopRole.Adviser);
    }

    [Fact]
    public void RequestFingerprint_IsStableForSameContentAndDiffersOtherwise()
    {
        var a = RequestFingerprint.Compute(RequestKeyScopes.OpenJob, new { Id = 1, Text = "x" });
        var b = RequestFingerprint.Compute(RequestKeyScopes.OpenJob, new { Id = 1, Text = "x" });
        var c = RequestFingerprint.Compute(RequestKeyScopes.OpenJob, new { Id = 2, Text = "x" });
        var d = RequestFingerprint.Compute("other.scope", new { Id = 1, Text = "x" });

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.NotEqual(a, d);
        Assert.Equal(64, a.Length);
    }

    [Fact]
    public void WorkshopScope_RequiresAnActiveMemberAndDerivesJobVisibility()
    {
        var scope = _staff.ResolveWorkshopScope().Value;
        Assert.True(scope.SeesAllJobs);
        Assert.False(scope.SeesAgeingAlert);

        Assert.False(new WorkshopScope(_workshopId, _memberId, WorkshopRole.Mechanic).SeesAllJobs);
        Assert.True(new WorkshopScope(_workshopId, _memberId, WorkshopRole.Manager).SeesAgeingAlert);

        _staff.MemberId.Returns((Guid?)null);
        Assert.Equal(GarageErrors.Auth.Unauthorized.Code, _staff.ResolveWorkshopScope().FirstError.Code);
    }

    [Theory]
    [InlineData(null, true, 0)]
    [InlineData("Open,InProgress", true, 2)]
    [InlineData("open, open", true, 1)]
    [InlineData("Parked", false, 0)]
    [InlineData("1", false, 0)]
    public void StatusFilter_ParsesNamesOnly(string? raw, bool valid, int count)
    {
        Assert.Equal(valid, JobListFilterParser.TryParseStatuses(raw, out var statuses));
        Assert.Equal(count, statuses.Count);
    }

    [Fact]
    public void AssignedFilter_ResolvesMeNoneAndMemberIds()
    {
        var other = Guid.NewGuid();
        Assert.Equal((JobAssignedFilter.Member, _memberId), JobListFilterParser.ParseAssigned("me", _memberId));
        Assert.Equal((JobAssignedFilter.Unassigned, (Guid?)null), JobListFilterParser.ParseAssigned("NONE", _memberId));
        Assert.Equal((JobAssignedFilter.Member, other), JobListFilterParser.ParseAssigned(other.ToString(), _memberId));
        Assert.Equal((JobAssignedFilter.Any, (Guid?)null), JobListFilterParser.ParseAssigned(null, _memberId));
        Assert.False(JobListFilterParser.IsValidAssigned("someone"));
        Assert.False(new ListJobsQueryValidator().Validate(new ListJobsQuery("Parked", null, null)).IsValid);
    }

    [Fact]
    public async Task OpenJob_SameContentGivesSameFingerprintSoRetriesReplay()
    {
        var captured = new List<OpenJobInput>();
        _jobs.OpenJobAsync(Arg.Do<OpenJobInput>(captured.Add), Arg.Any<CancellationToken>())
            .Returns(Error.Unexpected());
        var handler = new OpenJobCommandHandler(_jobs, _staff, _time);
        var command = new OpenJobCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new JobIntakeDto(100, 4, "Noise", null, null, null),
            null,
            null);

        await handler.Handle(command, CancellationToken.None);
        await handler.Handle(command, CancellationToken.None);
        await handler.Handle(command with { Intake = command.Intake! with { OdometerKm = 101 } }, CancellationToken.None);

        Assert.Equal(3, captured.Count);
        Assert.Equal(captured[0].RequestFingerprint, captured[1].RequestFingerprint);
        Assert.NotEqual(captured[0].RequestFingerprint, captured[2].RequestFingerprint);
        Assert.All(captured, c => Assert.Equal(_memberId, c.Scope.MemberId));
        Assert.All(captured, c => Assert.Equal(Now, c.Now));
    }

    [Fact]
    public async Task RevisionedHandlers_PassTheExpectedRevisionToTheGate()
    {
        var changes = new List<JobRevisionedChange>();
        _jobs.ChangeJobAsync(Arg.Do<JobRevisionedChange>(changes.Add), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Error.Unexpected());
        var jobId = Guid.NewGuid();
        var assignee = Guid.NewGuid();

        await new ChangeJobIntakeCommandHandler(_jobs, _staff, _time).Handle(
            new ChangeJobIntakeCommand(jobId, 5, new JobIntakeDto(null, null, null, null, null, null), null),
            CancellationToken.None);
        await new ChangeJobStatusCommandHandler(_jobs, _staff, _time).Handle(
            new ChangeJobStatusCommand(jobId, 6, JobWorkStatus.InProgress, JobDelayReason.None),
            CancellationToken.None);
        await new AssignJobCommandHandler(_jobs, _staff, _time).Handle(
            new AssignJobCommand(jobId, 7, assignee),
            CancellationToken.None);

        Assert.Equal([5, 6, 7], changes.Select(c => c.ExpectedRevision));
        Assert.All(changes, c => Assert.Equal(jobId, c.JobId));
        Assert.Equal(assignee, changes[2].AssigneeToVerify);
    }

    [Fact]
    public async Task Handlers_RefuseCallersWithoutAWorkshopMembership()
    {
        _staff.IsAuthenticated.Returns(false);

        var open = await new OpenJobCommandHandler(_jobs, _staff, _time).Handle(
            new OpenJobCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, null),
            CancellationToken.None);
        var note = await new AddJobNoteCommandHandler(_jobs, _staff, _time).Handle(
            new AddJobNoteCommand(Guid.NewGuid(), Guid.NewGuid(), "x"),
            CancellationToken.None);
        var search = await new SearchCustomersQueryHandler(_customers, _staff).Handle(
            new SearchCustomersQuery("asha"),
            CancellationToken.None);

        Assert.Equal(ErrorType.Unauthorized, open.FirstError.Type);
        Assert.Equal(ErrorType.Unauthorized, note.FirstError.Type);
        Assert.Equal(ErrorType.Unauthorized, search.FirstError.Type);
        await _jobs.DidNotReceiveWithAnyArgs().OpenJobAsync(default!, default);
    }

    [Fact]
    public async Task CustomerHandlers_ScopeToSessionWorkshopAndSkipBlankSearch()
    {
        var blank = await new SearchCustomersQueryHandler(_customers, _staff).Handle(
            new SearchCustomersQuery("   "),
            CancellationToken.None);
        Assert.Empty(blank.Value);
        await _customers.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);

        _customers.CreateCustomerAsync(Arg.Any<Customer>(), Arg.Any<CancellationToken>())
            .Returns(ci => new CustomerDto(
                ci.Arg<Customer>().Id,
                ci.Arg<Customer>().Name,
                ci.Arg<Customer>().Phone,
                ci.Arg<Customer>().Email,
                Now,
                []));
        var created = await new CreateCustomerCommandHandler(_customers, _staff, Substitute.For<ICustomerMessaging>(), _time).Handle(
            new CreateCustomerCommand("Asha", "98765 43210"),
            CancellationToken.None);
        Assert.Equal("Asha", created.Value.Name);
        await _customers.Received(1).CreateCustomerAsync(
            Arg.Is<Customer>(c => c.WorkshopId == _workshopId && c.PhoneNormalized == "919876543210"),
            Arg.Any<CancellationToken>());

        var invalid = await new CreateCustomerCommandHandler(_customers, _staff, Substitute.For<ICustomerMessaging>(), _time).Handle(
            new CreateCustomerCommand("Asha", "no digits"),
            CancellationToken.None);
        Assert.Equal(GarageErrors.Customer.InvalidPhone.Code, invalid.FirstError.Code);
    }

    [Fact]
    public void RevisionConflict_CarriesTheCurrentJob()
    {
        var current = new JobDetailDto(
            Guid.NewGuid(), "7", JobMode.Standalone, JobWorkStatus.Open, JobDelayReason.None, 6, Guid.NewGuid(),
            Guid.NewGuid(), "Asha", "9", null, "MH12", null, Now, Now, null, "Asia/Kolkata",
            new JobIntakeDto(null, null, null, null, null, null), null, null, [], []);

        var error = JobConflicts.RevisionConflict(current);

        Assert.Equal(ErrorType.Conflict, error.Type);
        Assert.Equal(GarageErrors.Job.RevisionConflict.Code, error.Code);
        Assert.Same(current, error.Metadata![JobConflicts.CurrentMetadataKey]);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
