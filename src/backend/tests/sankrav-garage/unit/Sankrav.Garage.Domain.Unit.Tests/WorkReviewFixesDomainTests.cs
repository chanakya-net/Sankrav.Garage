using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Domain.Work;

namespace Sankrav.Garage.Domain.Unit.Tests;

/// <summary>
/// Completion and approval rules from the Stage 5 review: declined work that was used is never dropped, removing
/// approved work is a difference, and staff evidence notes fit their column.
/// </summary>
public sealed class WorkReviewFixesDomainTests
{
    private static readonly DateTimeOffset Wednesday = new(2026, 12, 16, 4, 30, 0, TimeSpan.Zero);
    private static readonly Guid WorkshopId = Guid.NewGuid();
    private static readonly JobActor Adviser = new(Guid.NewGuid(), WorkshopRole.Adviser);

    [Theory]
    [InlineData(JobApprovalState.None, JobDelayReason.WaitingForApproval, JobDelayReason.None)]
    [InlineData(JobApprovalState.CustomerDeclinedSome, JobDelayReason.WaitingForApproval, JobDelayReason.None)]
    [InlineData(JobApprovalState.WaitingForApproval, JobDelayReason.WaitingForApproval, JobDelayReason.WaitingForApproval)]
    [InlineData(JobApprovalState.CustomerDeclinedSome, JobDelayReason.WaitingForParts, JobDelayReason.WaitingForParts)]
    public void ApprovalAnswerOnlyClearsResolvedDelay(JobApprovalState state, JobDelayReason before, JobDelayReason expected)
    {
        var job = OpenJob();
        var change = job.ChangeStatus(job.Revision, JobWorkStatus.InProgress, before, Adviser, Wednesday);
        Assert.False(change.IsError);
        job.SetApprovalState(state);
        var revision = job.Revision;
        var result = job.RecordExternalChange(
            JobEventKind.ApprovalRecorded, [new JobFieldChange("approval", null, "Approved")], null, Wednesday);
        Assert.False(result.IsError);
        Assert.Equal(expected, job.DelayReason);
        Assert.Equal(revision + 1, job.Revision);
    }

    [Fact]
    public void Completion_DeclinedLineWithWorkRecorded_BlocksWithTheLineId()
    {
        var job = OpenJob();
        var oil = Line(job, "Engine oil", 4, 60_000);
        var wipers = Line(job, "Wiper blades", 1, 35_000);
        var lines = new[]
        {
            Source(oil, used: 4, Decision(ApprovalLineDecision.Approved, 4, 60_000)),
            Source(wipers, used: 1, Decision(ApprovalLineDecision.Declined, 1, 35_000)),
        };

        var built = CompletionBuilder.Build(Input(job, lines, null), out var uncovered);

        Assert.True(built.IsError);
        Assert.Equal("Completion.LinesNeedApproval", built.FirstError.Code);
        Assert.Equal([wipers.Id], uncovered);
        var named = Assert.IsType<IReadOnlyList<Guid>>(
            built.FirstError.Metadata![GarageErrors.Completion.LineIdsMetadataKey],
            exactMatch: false);
        Assert.Equal([wipers.Id], named);
    }

    [Fact]
    public void Completion_DeclinedLineWithNothingRecorded_IsListedAsDeclinedAndNotCharged()
    {
        var job = OpenJob();
        var oil = Line(job, "Engine oil", 4, 60_000);
        var wipers = Line(job, "Wiper blades", 1, 35_000);
        var lines = new[]
        {
            Source(oil, used: 4, Decision(ApprovalLineDecision.Approved, 4, 60_000)),
            Source(wipers, used: 0, Decision(ApprovalLineDecision.Declined, 1, 35_000)),
        };

        var built = CompletionBuilder.Build(Input(job, lines, null), out var uncovered);

        Assert.False(built.IsError);
        Assert.Empty(uncovered);
        Assert.Equal(240_000, built.Value.TotalPaise);
        Assert.Equal(wipers.Id, Assert.Single(built.Value.Declined).LineId);
    }

    [Fact]
    public void Completion_RemovingAnApprovedLine_IsADifferenceThatNeedsAReason()
    {
        var job = OpenJob();
        var oil = Line(job, "Engine oil", 4, 60_000);
        var filter = Line(job, "Oil filter", 1, 35_000);
        filter.Remove(Wednesday);
        var lines = new[]
        {
            Source(oil, used: 4, Decision(ApprovalLineDecision.Approved, 4, 60_000)),
            Source(filter, used: 0, Decision(ApprovalLineDecision.Approved, 1, 35_000)),
        };

        var withoutReason = CompletionBuilder.Build(Input(job, lines, null), out _);
        Assert.Equal("Completion.DifferenceReasonRequired", withoutReason.FirstError.Code);

        var withReason = CompletionBuilder.Build(Input(job, lines, "Filter was not needed after all"), out _);
        Assert.False(withReason.IsError);
        Assert.Equal(275_000, withReason.Value.ApprovedTotalPaise);
        Assert.Equal(-35_000, withReason.Value.DifferencePaise);
    }

    [Fact]
    public void StaffEvidenceNote_IsLimitedToItsColumnSize()
    {
        var item = new ApprovalItemDecision(Guid.NewGuid(), ApprovalLineDecision.Approved, 1, 100, "hash", null);
        ApprovalCreateInput Input(string note) =>
            new(WorkshopId, Guid.NewGuid(), Guid.NewGuid(), null, "Ravi", ApprovalMethod.Phone, null, note, Guid.NewGuid());
        var evidence = new ApprovalEvidence(null, null, null, ApprovalConcern.None);

        var fits = Approval.Create(Input(new string('a', Approval.EvidenceNoteMaxLength)), [item], evidence, Wednesday);
        var tooLong = Approval.Create(Input(new string('a', Approval.EvidenceNoteMaxLength + 1)), [item], evidence, Wednesday);

        Assert.False(fits.IsError);
        Assert.Equal("Approval.InvalidEvidenceNote", tooLong.FirstError.Code);
    }

    [Fact]
    public void CorrectionAllowsOptionalNotesAndRequiresANonzeroChange()
    {
        var line = Line(OpenJob(), "Filter", 1, 100);
        var input = new WorkEntryInput(Guid.NewGuid(), line.Id, -1, WorkEntryKind.Correction, null);
        var entry = WorkEntry.Create(line, input, Adviser.MemberId, false, Wednesday).Value;

        Assert.Null(entry.Reason);
        Assert.True(entry.HasSameContent(input with { Reason = " " }, Adviser.MemberId));
        Assert.False(WorkEntry.Create(line, input with { Reason = "A" }, Adviser.MemberId, false, Wednesday).IsError);
        Assert.True(WorkEntry.Create(line, input with { Quantity = 0 }, Adviser.MemberId, false, Wednesday).IsError);
        var tooLong = input with { Reason = new string('a', WorkEntry.ReasonMaxLength + 1) };
        Assert.True(WorkEntry.Create(line, tooLong, Adviser.MemberId, false, Wednesday).IsError);
    }

    private static Job OpenJob()
    {
        var customer = Customer.Create(WorkshopId, "Asha Rao", "+91 98765 43210", Wednesday).Value;
        var vehicle = Vehicle.Create(WorkshopId, customer.Id, "MH 12 AB 1234", "Swift", Wednesday).Value;
        var opened = Job.Open(
            new JobOpenInput(Guid.NewGuid(), "1042", customer, vehicle, JobIntakeDetails.Empty, null, null, Adviser),
            Wednesday);
        return opened.Value.Job;
    }

    private static JobLine Line(Job job, string description, decimal quantity, long price) =>
        JobLine.Create(
            job,
            new JobLineInput(
                JobLineKind.Part,
                description,
                $"{description} is worn out",
                $"Without {description} the car is unsafe",
                "pc",
                quantity,
                price),
            Adviser.MemberId,
            0,
            Wednesday).Value;

    private static LineDecision Decision(ApprovalLineDecision decision, decimal quantity, long price) =>
        new(decision, quantity, price, "hash", Wednesday);

    private static CompletionSourceLine Source(JobLine line, decimal used, LineDecision latest) =>
        new(line, new CoverageLine(line.Id, line.PlannedQuantity, line.UnitPricePaise, used, line.WordingHash, latest));

    private static CompletionBuildInput Input(Job job, CompletionSourceLine[] lines, string? reason) =>
        new(new WorkshopReceiptSnapshot("Apex", "999", "Road", "Asia/Kolkata"), job, lines, reason, null, Wednesday);
}
