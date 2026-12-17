using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// An entry in a job's history. Events are written in the same transaction as the change
/// and are never edited or deleted.
/// </summary>
public sealed class JobEvent
{
    private JobEvent()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public JobEventKind Kind { get; private set; }
    public IReadOnlyList<JobFieldChange> Changes { get; private set; } = [];
    public Guid? MemberId { get; private set; }
    public DateTimeOffset At { get; private set; }

    public static JobEvent Record(
        Job job,
        JobEventKind kind,
        IReadOnlyList<JobFieldChange> changes,
        Guid? memberId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        return RecordForJob(job.WorkshopId, job.Id, kind, changes, memberId, now);
    }

    public static JobEvent RecordForJob(
        Guid workshopId,
        Guid jobId,
        JobEventKind kind,
        IReadOnlyList<JobFieldChange> changes,
        Guid? memberId,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            WorkshopId = workshopId,
            JobId = jobId,
            Kind = kind,
            Changes = changes,
            MemberId = memberId,
            At = now,
        };
}
