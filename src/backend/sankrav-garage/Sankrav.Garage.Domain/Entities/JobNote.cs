using ErrorOr;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

/// <summary>
/// A note on a job. The ID is made on the phone so a retry saves the note once. Notes never
/// change the job revision, so two phones can add notes to one job at the same moment.
/// Notes are never edited or deleted.
/// </summary>
public sealed class JobNote
{
    public const int BodyMaxLength = 4000;

    private JobNote()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkshopId { get; private set; }
    public Guid JobId { get; private set; }
    public string Body { get; private set; } = string.Empty;
    public Guid MemberId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static ErrorOr<JobNote> Create(Guid noteId, Job job, string body, Guid memberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (noteId == Guid.Empty)
        {
            return GarageErrors.Job.InvalidNote;
        }

        if (string.IsNullOrWhiteSpace(body) || body.Trim().Length > BodyMaxLength)
        {
            return GarageErrors.Job.InvalidNote;
        }

        return new JobNote
        {
            Id = noteId,
            WorkshopId = job.WorkshopId,
            JobId = job.Id,
            Body = body.Trim(),
            MemberId = memberId,
            CreatedAt = now,
        };
    }

    public bool HasSameContent(Guid jobId, string body, Guid memberId) =>
        JobId == jobId && MemberId == memberId && string.Equals(Body, body?.Trim(), StringComparison.Ordinal);
}
