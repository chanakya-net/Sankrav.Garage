using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Domain.Entities;

public sealed record JobActor(Guid MemberId, WorkshopRole Role);

public sealed record JobOpenInput(
    Guid JobId,
    string JobNumber,
    Customer Customer,
    Vehicle Vehicle,
    JobIntakeDetails Intake,
    DateOnly? ExpectedHandover,
    Guid? AssigneeMemberId,
    JobActor Actor);

public sealed record OpenedJob(Job Job, JobIntake Intake, JobEvent Event);

/// <summary>
/// Result of a revisioned change. Event is null when nothing changed, in which case the revision is not raised.
/// </summary>
public sealed record JobChange(JobEvent? Event);

/// <summary>
/// A job on the workshop job book. A job never expires: it stays open across midnights until it is
/// delivered or cancelled. Every change to status, intake or assignment must name the revision the
/// person was looking at; a stale revision is refused. Notes do not touch the revision.
/// </summary>
public sealed class Job
{
    public const int JobNumberMaxLength = 32;

    private Job()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public string JobNumber { get; private set; } = string.Empty;
    public JobMode Mode { get; private set; } = JobMode.Standalone;
    public JobWorkStatus WorkStatus { get; private set; }
    public JobDelayReason DelayReason { get; private set; }
    public int Revision { get; private set; }
    public DateOnly? ExpectedHandover { get; private set; }
    public DateTimeOffset OpenedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public Guid CustomerId { get; private set; }
    public Guid VehicleId { get; private set; }
    public string CustomerNameAtIntake { get; private set; } = string.Empty;
    public string CustomerPhoneAtIntake { get; private set; } = string.Empty;

    /// <summary>Digits only, so a search for 9876543210 finds a job opened for "+91 98765 43210".</summary>
    public string CustomerPhoneNormalizedAtIntake { get; private set; } = string.Empty;
    public string RegistrationAtIntake { get; private set; } = string.Empty;
    public string RegistrationNormalizedAtIntake { get; private set; } = string.Empty;
    public string? MakeModelAtIntake { get; private set; }
    public Guid? AssignedMemberId { get; private set; }
    public JobApprovalState ApprovalState { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? DeliveredAt { get; private set; }
    public string? ExternalBillNumber { get; private set; }
    public string? DifferenceReason { get; private set; }

    public bool IsClosed => JobStatusRules.IsClosed(WorkStatus);

    // Completed work is still on the floor, but must be reopened before any edits.
    public bool IsWorkComplete => WorkStatus == JobWorkStatus.WorkComplete;
    public bool IsWorkLocked => IsClosed || IsWorkComplete;

    public static ErrorOr<OpenedJob> Open(JobOpenInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Vehicle.CustomerId != input.Customer.Id
            || input.Vehicle.WorkshopId != input.Customer.WorkshopId)
        {
            return GarageErrors.Job.VehicleNotOwnedByCustomer;
        }

        var intake = input.Intake.Normalize();
        if (intake.IsError)
        {
            return intake.Errors;
        }

        var job = new Job
        {
            Id = input.JobId,
            WorkshopId = input.Customer.WorkshopId,
            JobNumber = input.JobNumber,
            Mode = JobMode.Standalone,
            WorkStatus = JobWorkStatus.Open,
            DelayReason = JobDelayReason.None,
            Revision = 1,
            ExpectedHandover = input.ExpectedHandover,
            OpenedAt = now,
            UpdatedAt = now,
            CustomerId = input.Customer.Id,
            VehicleId = input.Vehicle.Id,
            CustomerNameAtIntake = input.Customer.Name,
            CustomerPhoneAtIntake = input.Customer.Phone,
            CustomerPhoneNormalizedAtIntake = input.Customer.PhoneNormalized,
            RegistrationAtIntake = input.Vehicle.RegistrationNumber,
            RegistrationNormalizedAtIntake = input.Vehicle.RegistrationNormalized,
            MakeModelAtIntake = input.Vehicle.MakeModel,
            AssignedMemberId = input.AssigneeMemberId,
        };

        var changes = new List<JobFieldChange>();
        JobFieldChange.Track(changes, "jobNumber", null, job.JobNumber);
        JobFieldChange.Track(changes, "workStatus", null, job.WorkStatus.ToString());
        JobFieldChange.Track(changes, "customerName", null, job.CustomerNameAtIntake);
        JobFieldChange.Track(changes, "registrationNumber", null, job.RegistrationAtIntake);
        JobFieldChange.Track(changes, "expectedHandover", null, job.ExpectedHandover);
        JobFieldChange.Track(changes, "assignee", null, job.AssignedMemberId);

        var jobIntake = JobIntake.Create(job.Id, job.WorkshopId, intake.Value);
        var opened = JobEvent.Record(job, JobEventKind.Opened, changes, input.Actor.MemberId, now);
        return new OpenedJob(job, jobIntake, opened);
    }

    public ErrorOr<JobChange> ChangeIntake(
        int expectedRevision,
        JobIntake intake,
        JobIntakeDetails details,
        DateOnly? expectedHandover,
        JobActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(intake);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(actor);
        var guard = EnsureEditable(expectedRevision);
        if (guard.IsError)
        {
            return guard.Errors;
        }

        var normalized = details.Normalize();
        if (normalized.IsError)
        {
            return normalized.Errors;
        }

        var changes = intake.Apply(normalized.Value);
        JobFieldChange.Track(changes, "expectedHandover", ExpectedHandover, expectedHandover);
        ExpectedHandover = expectedHandover;
        return Commit(JobEventKind.IntakeChanged, changes, actor, now);
    }

    /// <summary>
    /// Moves the work status and/or sets the reason for delay. A null delay reason keeps the current one. Work complete
    /// clears the delay (as completing does) and refuses a new one; reopening may keep or clear it.
    /// </summary>
    public ErrorOr<JobChange> ChangeStatus(
        int expectedRevision,
        JobWorkStatus target,
        JobDelayReason? delayReason,
        JobActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var reopening = target == JobWorkStatus.InProgress
            && (delayReason is null || delayReason == JobDelayReason.None || delayReason == DelayReason);
        var guard = EnsureEditable(expectedRevision, allowCompleted: reopening);
        if (guard.IsError)
        {
            return guard.Errors;
        }

        var completing = target == JobWorkStatus.WorkComplete;
        if (completing && delayReason is { } asked && asked != JobDelayReason.None)
        {
            return GarageErrors.Job.InvalidStatusMove;
        }

        var delay = completing ? JobDelayReason.None : delayReason ?? DelayReason;
        if (!Enum.IsDefined(target) || !Enum.IsDefined(delay))
        {
            return GarageErrors.Job.InvalidStatusMove;
        }

        var changes = new List<JobFieldChange>();
        var kind = JobEventKind.DelayReasonChanged;
        if (target != WorkStatus)
        {
            var allowed = JobStatusRules.CheckMove(WorkStatus, target, actor.Role);
            if (allowed.IsError)
            {
                return allowed.Errors;
            }

            JobFieldChange.Track(changes, "workStatus", WorkStatus.ToString(), target.ToString());
            if (IsWorkComplete)
            {
                // Keep historical documents, but invalidate their authority to deliver after further changes.
                CompletedAt = null;
            }

            WorkStatus = target;
            kind = JobEventKind.StatusChanged;
            if (IsClosed)
            {
                ClosedAt = now;
                delay = JobDelayReason.None;
            }
        }

        JobFieldChange.Track(changes, "delayReason", DelayReason.ToString(), delay.ToString());
        DelayReason = delay;
        return Commit(kind, changes, actor, now);
    }

    public ErrorOr<JobChange> Assign(int expectedRevision, Guid? memberId, JobActor actor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var guard = EnsureEditable(expectedRevision);
        if (guard.IsError)
        {
            return guard.Errors;
        }

        var changes = new List<JobFieldChange>();
        JobFieldChange.Track(changes, "assignee", AssignedMemberId, memberId);
        AssignedMemberId = memberId;
        return Commit(JobEventKind.AssignmentChanged, changes, actor, now);
    }

    /// <summary>A revisioned change to the job's lines. The caller records what changed; the revision goes up once.</summary>
    public ErrorOr<JobChange> RecordLineChange(
        int expectedRevision,
        JobEventKind kind,
        List<JobFieldChange> changes,
        JobActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(actor);
        var guard = EnsureEditable(expectedRevision);
        return guard.IsError ? guard.Errors : Commit(kind, changes, actor.MemberId, now);
    }

    /// <summary>
    /// A change that arrives without a revision: the customer's online answer. It still raises the revision, so a staff
    /// screen showing the old state gets a conflict instead of overwriting the answer.
    /// </summary>
    public ErrorOr<JobChange> RecordExternalChange(JobEventKind kind, List<JobFieldChange> changes, Guid? memberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (IsWorkLocked)
        {
            return GarageErrors.Job.Closed;
        }

        // The answer and the reason it resolved belong to one revision, including online answers.
        if (kind == JobEventKind.ApprovalRecorded && DelayReason == JobDelayReason.WaitingForApproval
            && ApprovalState is JobApprovalState.None or JobApprovalState.CustomerDeclinedSome)
        {
            JobFieldChange.Track(changes, "delayReason", DelayReason.ToString(), JobDelayReason.None.ToString());
            DelayReason = JobDelayReason.None;
        }

        return Commit(kind, changes, memberId, now);
    }

    /// <summary>Stores the coverage check's answer. Returns true when it changed.</summary>
    public bool SetApprovalState(JobApprovalState state)
    {
        if (ApprovalState == state)
        {
            return false;
        }

        ApprovalState = state;
        return true;
    }

    /// <summary>Freezes the completion and moves the job to Work complete. Completing again makes a new summary.</summary>
    public ErrorOr<JobChange> Complete(
        int expectedRevision,
        string? differenceReason,
        string? billNumber,
        JobActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var guard = EnsureEditable(expectedRevision);
        if (guard.IsError)
        {
            return guard.Errors;
        }

        if (WorkStatus == JobWorkStatus.Draft)
        {
            return GarageErrors.Job.InvalidStatusMove;
        }

        var changes = new List<JobFieldChange>();
        JobFieldChange.Track(changes, "workStatus", WorkStatus.ToString(), JobWorkStatus.WorkComplete.ToString());
        JobFieldChange.Track(changes, "differenceReason", DifferenceReason, differenceReason);
        JobFieldChange.Track(changes, "externalBillNumber", ExternalBillNumber, billNumber ?? ExternalBillNumber);
        changes.Add(new JobFieldChange("completedAt", CompletedAt?.ToString("O"), now.ToString("O")));
        WorkStatus = JobWorkStatus.WorkComplete;
        DelayReason = JobDelayReason.None;
        CompletedAt = now;
        DifferenceReason = differenceReason;
        ExternalBillNumber = billNumber ?? ExternalBillNumber;
        return Commit(JobEventKind.JobCompleted, changes, actor.MemberId, now);
    }

    /// <summary>
    /// Hands the vehicle back. Needs a completion summary; a bill number is optional. A null bill number keeps the saved
    /// one; any other value (an empty one meaning "no bill") must match it. Closes the job to edits.
    /// </summary>
    public ErrorOr<JobChange> Deliver(int expectedRevision, string? billNumber, JobActor actor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var guard = EnsureEditable(expectedRevision, allowCompleted: true);
        if (guard.IsError)
        {
            return guard.Errors;
        }

        if (WorkStatus != JobWorkStatus.WorkComplete || CompletedAt is null)
        {
            return GarageErrors.Completion.NotCompleted;
        }

        if (billNumber is not null && !string.Equals(billNumber, ExternalBillNumber ?? string.Empty, StringComparison.Ordinal))
        {
            return GarageErrors.Job.Closed;
        }

        var changes = new List<JobFieldChange>();
        JobFieldChange.Track(changes, "workStatus", WorkStatus.ToString(), JobWorkStatus.Delivered.ToString());
        WorkStatus = JobWorkStatus.Delivered;
        DeliveredAt = now;
        ClosedAt = now;
        DelayReason = JobDelayReason.None;
        return Commit(JobEventKind.JobDelivered, changes, actor.MemberId, now);
    }

    public bool IsAssignedTo(Guid? memberId) => memberId.HasValue && AssignedMemberId == memberId;

    /// <summary>
    /// True when the job is still on the floor and has been open for longer than the workshop's ageing setting.
    /// Worked out from stored instants, so midnight never changes a job.
    /// </summary>
    public bool IsAgeing(DateTimeOffset now, int ageingAfterDays) =>
        !IsClosed && ageingAfterDays > 0 && now - OpenedAt > TimeSpan.FromDays(ageingAfterDays);

    public static int DaysOpen(DateTimeOffset openedAt, DateTimeOffset now) =>
        now <= openedAt ? 0 : (int)Math.Floor((now - openedAt).TotalDays);

    private ErrorOr<Success> EnsureEditable(int expectedRevision, bool allowCompleted = false)
    {
        if (expectedRevision != Revision)
        {
            return GarageErrors.Job.RevisionConflict;
        }

        return IsClosed || (IsWorkComplete && !allowCompleted) ? GarageErrors.Job.Closed : Result.Success;
    }

    private JobChange Commit(JobEventKind kind, List<JobFieldChange> changes, JobActor actor, DateTimeOffset now) =>
        Commit(kind, changes, actor.MemberId, now);

    private JobChange Commit(JobEventKind kind, List<JobFieldChange> changes, Guid? memberId, DateTimeOffset now)
    {
        if (changes.Count == 0)
        {
            return new JobChange(null);
        }

        Revision++;
        UpdatedAt = now;
        return new JobChange(JobEvent.Record(this, kind, changes, memberId, now));
    }
}
