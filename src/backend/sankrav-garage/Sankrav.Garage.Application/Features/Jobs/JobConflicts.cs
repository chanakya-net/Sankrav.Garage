using ErrorOr;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Jobs;

public static class JobConflicts
{
    /// <summary>Metadata key under which a 409 carries the job as it is now on the server.</summary>
    public const string CurrentMetadataKey = "current";

    public static Error RevisionConflict(JobDetailDto current)
    {
        var template = GarageErrors.Job.RevisionConflict;
        return Error.Conflict(
            template.Code,
            template.Description,
            new Dictionary<string, object> { [CurrentMetadataKey] = current });
    }
}

/// <summary>
/// Every command that changes a job's status, intake, lines or assignment implements this, so it names the
/// revision the person was looking at. Notes and photos do not.
/// </summary>
public interface IRevisionedJobCommand
{
    Guid JobId { get; }
    int ExpectedRevision { get; }
}
