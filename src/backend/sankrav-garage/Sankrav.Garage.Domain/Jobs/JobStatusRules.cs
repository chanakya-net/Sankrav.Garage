using ErrorOr;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Jobs;

public sealed record JobStatusMove(JobWorkStatus From, JobWorkStatus To, IReadOnlySet<WorkshopRole> Roles);

/// <summary>
/// The single table of allowed work-status moves and the roles that may make each one.
/// Any move missing from this table is refused. Delivery is not a status move: it goes through
/// Job.Deliver, which needs a completion summary (stage 5).
/// </summary>
public static class JobStatusRules
{
    private static readonly IReadOnlySet<WorkshopRole> Everyone = new HashSet<WorkshopRole>
    {
        WorkshopRole.Owner,
        WorkshopRole.Manager,
        WorkshopRole.Adviser,
        WorkshopRole.Mechanic,
    };

    private static readonly IReadOnlySet<WorkshopRole> AdviserAndUp = new HashSet<WorkshopRole>
    {
        WorkshopRole.Owner,
        WorkshopRole.Manager,
        WorkshopRole.Adviser,
    };

    private static readonly IReadOnlySet<WorkshopRole> ManagerAndUp = new HashSet<WorkshopRole>
    {
        WorkshopRole.Owner,
        WorkshopRole.Manager,
    };

    public static IReadOnlyList<JobStatusMove> Moves { get; } =
    [
        new(JobWorkStatus.Draft, JobWorkStatus.Open, AdviserAndUp),
        new(JobWorkStatus.Open, JobWorkStatus.InProgress, Everyone),
        new(JobWorkStatus.InProgress, JobWorkStatus.WorkComplete, Everyone),
        new(JobWorkStatus.WorkComplete, JobWorkStatus.InProgress, ManagerAndUp),
        new(JobWorkStatus.Draft, JobWorkStatus.Cancelled, AdviserAndUp),
        new(JobWorkStatus.Open, JobWorkStatus.Cancelled, AdviserAndUp),
        new(JobWorkStatus.InProgress, JobWorkStatus.Cancelled, ManagerAndUp),
    ];

    public static bool IsClosed(JobWorkStatus status) =>
        status is JobWorkStatus.Delivered or JobWorkStatus.Cancelled;

    public static ErrorOr<Success> CheckMove(JobWorkStatus from, JobWorkStatus to, WorkshopRole role)
    {
        var move = Moves.FirstOrDefault(m => m.From == from && m.To == to);
        if (move is null)
        {
            return GarageErrors.Job.InvalidStatusMove;
        }

        return move.Roles.Contains(role) ? Result.Success : GarageErrors.Job.StatusMoveForbidden;
    }

    public static IReadOnlyList<JobWorkStatus> AllowedTargets(JobWorkStatus from, WorkshopRole role) =>
        Moves.Where(m => m.From == from && m.Roles.Contains(role)).Select(m => m.To).ToArray();
}
