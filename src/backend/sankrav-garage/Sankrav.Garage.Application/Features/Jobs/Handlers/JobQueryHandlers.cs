using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Jobs.Handlers;

public sealed record ListJobsQuery(string? Status, string? Assigned, string? Search);

public sealed class ListJobsQueryValidator : AbstractValidator<ListJobsQuery>
{
    public ListJobsQueryValidator()
    {
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.Status)
            .Must(s => JobListFilterParser.TryParseStatuses(s, out _))
            .WithErrorCode("Job.InvalidStatusFilter")
            .WithMessage("Unknown job status in filter.");
        RuleFor(x => x.Assigned)
            .Must(a => JobListFilterParser.IsValidAssigned(a))
            .WithErrorCode("Job.InvalidAssignedFilter")
            .WithMessage("Assigned filter must be 'me', 'none' or a member ID.");
    }
}

public sealed class ListJobsQueryHandler(
    IJobPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobBookDto>> Handle(ListJobsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        _ = JobListFilterParser.TryParseStatuses(query.Status, out var statuses);
        var (assigned, memberId) = JobListFilterParser.ParseAssigned(query.Assigned, scope.Value.MemberId);
        var filter = new JobListFilter(statuses, assigned, memberId, query.Search?.Trim());
        return await persistence.ListJobsAsync(scope.Value, filter, timeProvider.GetUtcNow(), cancellationToken);
    }
}

public sealed record GetJobQuery(Guid JobId);

public sealed class GetJobQueryHandler(IJobPersistence persistence, ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<JobDetailDto>> Handle(GetJobQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.GetJobAsync(scope.Value, query.JobId, cancellationToken);
    }
}

public sealed record GetJobHistoryQuery(Guid JobId);

public sealed class GetJobHistoryQueryHandler(IJobPersistence persistence, ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<IReadOnlyList<JobEventDto>>> Handle(
        GetJobHistoryQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.GetHistoryAsync(scope.Value, query.JobId, cancellationToken);
    }
}

public sealed record ListJobAssigneesQuery;

public sealed class ListJobAssigneesQueryHandler(IJobPersistence persistence, ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<IReadOnlyList<JobAssigneeDto>>> Handle(
        ListJobAssigneesQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var assignees = await persistence.ListAssigneesAsync(scope.Value.WorkshopId, cancellationToken);
        return ErrorOrFactory.From(assignees);
    }
}

public static class JobListFilterParser
{
    public static bool TryParseStatuses(string? raw, out IReadOnlyList<JobWorkStatus> statuses)
    {
        statuses = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var parsed = new List<JobWorkStatus>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse<JobWorkStatus>(part, ignoreCase: true, out var status)
                || !Enum.IsDefined(status)
                || int.TryParse(part, out _))
            {
                return false;
            }

            parsed.Add(status);
        }

        statuses = parsed.Distinct().ToArray();
        return true;
    }

    public static bool IsValidAssigned(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
        || raw.Equals("me", StringComparison.OrdinalIgnoreCase)
        || raw.Equals("none", StringComparison.OrdinalIgnoreCase)
        || Guid.TryParse(raw, out _);

    public static (JobAssignedFilter Filter, Guid? MemberId) ParseAssigned(string? raw, Guid currentMemberId)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (JobAssignedFilter.Any, null);
        }

        if (raw.Equals("me", StringComparison.OrdinalIgnoreCase))
        {
            return (JobAssignedFilter.Member, currentMemberId);
        }

        if (raw.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return (JobAssignedFilter.Unassigned, null);
        }

        return Guid.TryParse(raw, out var memberId) ? (JobAssignedFilter.Member, memberId) : (JobAssignedFilter.Any, null);
    }
}
