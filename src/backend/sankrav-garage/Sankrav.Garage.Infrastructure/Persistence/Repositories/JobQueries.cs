using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Handlers;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Read side of the job book: lists, details, history and assignees. Never locks rows.</summary>
internal sealed class JobQueries(GarageDbContext dbContext)
{
    private const int JobBookLimit = 200;
    private const string AssigneeField = "assignee";
    private const string PriceChangedField = "priceChanged";

    public async Task<JobBookDto> ListJobsAsync(
        WorkshopScope scope,
        JobListFilter filter,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var workshop = await dbContext.Workshops
            .AsNoTracking()
            .SingleAsync(w => w.Id == scope.WorkshopId, cancellationToken);

        var rows = await ApplyFilter(scope, filter)
            .OrderByDescending(j => j.OpenedAt)
            .Take(JobBookLimit)
            .ToListAsync(cancellationToken);
        var assignees = await LoadAssigneesAsync(
            scope.WorkshopId,
            rows.Where(j => j.AssignedMemberId.HasValue).Select(j => j.AssignedMemberId!.Value).Distinct().ToArray(),
            cancellationToken);
        await tx.CommitAsync(cancellationToken);

        var jobs = rows.Select(j => new JobSummaryDto(
                j.Id,
                j.JobNumber,
                j.Mode,
                j.WorkStatus,
                j.DelayReason,
                j.Revision,
                j.CustomerNameAtIntake,
                j.CustomerPhoneAtIntake,
                j.RegistrationAtIntake,
                j.MakeModelAtIntake,
                j.OpenedAt,
                j.ExpectedHandover,
                FindAssignee(assignees, j.AssignedMemberId),
                scope.SeesAgeingAlert && j.IsAgeing(now, workshop.JobAgeingDays),
                Job.DaysOpen(j.OpenedAt, now)))
            .ToArray();
        return new JobBookDto(workshop.TimeZone, workshop.JobAgeingDays, jobs);
    }

    public async Task<ErrorOr<JobDetailDto>> GetJobAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId, cancellationToken);
        if (job is null || !CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        var detail = await BuildDetailAsync(scope, job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return detail;
    }

    public async Task<ErrorOr<IReadOnlyList<JobEventDto>>> GetHistoryAsync(
        WorkshopScope scope,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        var job = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.WorkshopId == scope.WorkshopId && j.Id == jobId, cancellationToken);
        if (job is null || !CanSee(scope, job))
        {
            return GarageErrors.Job.NotFound;
        }

        var events = await (
            from e in dbContext.JobEvents.AsNoTracking()
            join m in dbContext.WorkshopMembers.AsNoTracking()
                on new { e.WorkshopId, Id = e.MemberId } equals new { m.WorkshopId, Id = (Guid?)m.Id } into members
            from m in members.DefaultIfEmpty()
            join u in dbContext.StaffUsers.AsNoTracking()
                on (m != null ? (Guid?)m.StaffUserId : null) equals (Guid?)u.Id into users
            from u in users.DefaultIfEmpty()
            where e.WorkshopId == scope.WorkshopId && e.JobId == jobId
            orderby e.At, e.Kind
            select new { Event = e, DisplayName = u != null ? u.DisplayName : null })
            .ToListAsync(cancellationToken);
        var assigneeIds = events
            .SelectMany(x => x.Event.Changes)
            .Where(c => c.Field == AssigneeField)
            .SelectMany(c => new[] { c.From, c.To })
            .Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        var assignees = await LoadAssigneesAsync(scope.WorkshopId, assigneeIds, cancellationToken);
        var hidePrices = scope.Role == WorkshopRole.Mechanic
            && await dbContext.WorkshopDocumentSettings
                .AsNoTracking()
                .AnyAsync(s => s.WorkshopId == scope.WorkshopId && s.HidePricesFromMechanics, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return events
            .Select(x => new JobEventDto(
                x.Event.Id,
                x.Event.Kind,
                x.Event.Changes.Select(c => ToChangeDto(c, assignees, hidePrices)).ToArray(),
                x.Event.MemberId,
                x.DisplayName,
                x.Event.At))
            .ToArray();
    }

    public async Task<IReadOnlyList<JobAssigneeDto>> ListAssigneesAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(workshopId, cancellationToken);
        var assignees = await (
            from m in dbContext.WorkshopMembers.AsNoTracking()
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where m.WorkshopId == workshopId && m.Status == MembershipStatus.Active
            orderby u.DisplayName
            select new JobAssigneeDto(m.Id, u.DisplayName, m.Role))
            .ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return assignees;
    }

    private IQueryable<Job> ApplyFilter(WorkshopScope scope, JobListFilter filter)
    {
        var query = dbContext.Jobs.AsNoTracking().Where(j => j.WorkshopId == scope.WorkshopId);
        if (!scope.SeesAllJobs)
        {
            query = query.Where(j => j.AssignedMemberId == scope.MemberId);
        }

        if (filter.Statuses.Count > 0)
        {
            var statuses = filter.Statuses.ToArray();
            query = query.Where(j => statuses.Contains(j.WorkStatus));
        }

        query = filter.Assigned switch
        {
            JobAssignedFilter.Member => query.Where(j => j.AssignedMemberId == filter.AssignedMemberId),
            JobAssignedFilter.Unassigned => query.Where(j => j.AssignedMemberId == null),
            _ => query,
        };

        if (string.IsNullOrWhiteSpace(filter.Search))
        {
            return query;
        }

        var pattern = WorkshopTransactions.ContainsPattern(filter.Search);
        var digits = ContactNormalization.NormalizePhone(filter.Search);
        var registration = ContactNormalization.NormalizeRegistration(filter.Search);
        var matchDigits = digits.Length >= 3;
        var matchRegistration = registration.Length >= 2;
        return query.Where(j =>
            j.JobNumber == filter.Search
            || EF.Functions.ILike(j.CustomerNameAtIntake, pattern, @"\")
            || (matchDigits && j.CustomerPhoneNormalizedAtIntake.Contains(digits))
            || (matchRegistration && j.RegistrationNormalizedAtIntake.Contains(registration)));
    }

    public async Task<JobDetailDto> BuildDetailAsync(WorkshopScope scope, Job job, CancellationToken cancellationToken)
    {
        var workshop = await dbContext.Workshops
            .AsNoTracking()
            .Where(w => w.Id == scope.WorkshopId)
            .Select(w => new { w.TimeZone })
            .SingleAsync(cancellationToken);
        var intake = await dbContext.JobIntakes
            .AsNoTracking()
            .SingleAsync(i => i.WorkshopId == job.WorkshopId && i.JobId == job.Id, cancellationToken);
        var previousOdometer = await (
            from j in dbContext.Jobs.AsNoTracking()
            join i in dbContext.JobIntakes.AsNoTracking() on new { j.WorkshopId, JobId = j.Id }
                equals new { i.WorkshopId, i.JobId }
            where j.WorkshopId == job.WorkshopId && j.VehicleId == job.VehicleId && j.Id != job.Id
                && j.OpenedAt < job.OpenedAt && i.OdometerKm != null
                && j.WorkStatus != JobWorkStatus.Cancelled
            orderby j.OpenedAt descending
            select i.OdometerKm)
            .FirstOrDefaultAsync(cancellationToken);
        var notes = await (
            from n in dbContext.JobNotes.AsNoTracking()
            join m in dbContext.WorkshopMembers.AsNoTracking() on new { n.WorkshopId, Id = n.MemberId }
                equals new { m.WorkshopId, m.Id }
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where n.WorkshopId == job.WorkshopId && n.JobId == job.Id
            orderby n.CreatedAt
            select new JobNoteDto(n.Id, n.Body, n.MemberId, u.DisplayName, n.CreatedAt))
            .ToListAsync(cancellationToken);
        var assignees = await LoadAssigneesAsync(
            job.WorkshopId,
            job.AssignedMemberId is { } assigned ? [assigned] : [],
            cancellationToken);

        var customerEmail = scope.SeesAllJobs
            ? await dbContext.Customers
                .AsNoTracking()
                .Where(c => c.WorkshopId == job.WorkshopId && c.Id == job.CustomerId)
                .Select(c => c.Email)
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        var hideEstimate = intake.RoughEstimatePaise.HasValue && scope.Role == WorkshopRole.Mechanic
            && await dbContext.WorkshopDocumentSettings.AsNoTracking()
                .AnyAsync(s => s.WorkshopId == scope.WorkshopId && s.HidePricesFromMechanics, cancellationToken);
        var allowed = job.IsClosed ? [] : JobStatusRules.AllowedTargets(job.WorkStatus, scope.Role);
        return new JobDetailDto(
            job.Id,
            job.JobNumber,
            job.Mode,
            job.WorkStatus,
            job.DelayReason,
            job.Revision,
            job.CustomerId,
            job.VehicleId,
            job.CustomerNameAtIntake,
            job.CustomerPhoneAtIntake,
            customerEmail,
            job.RegistrationAtIntake,
            job.MakeModelAtIntake,
            job.OpenedAt,
            job.UpdatedAt,
            job.ExpectedHandover,
            workshop.TimeZone,
            JobIntakeMapping.ToDto(hideEstimate ? intake.Details with { RoughEstimatePaise = null } : intake.Details),
            FindAssignee(assignees, job.AssignedMemberId),
            previousOdometer,
            notes,
            allowed);
    }

    public async Task<JobNoteDto> ToNoteDtoAsync(JobNote note, CancellationToken cancellationToken)
    {
        var author = await (
            from m in dbContext.WorkshopMembers.AsNoTracking()
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where m.WorkshopId == note.WorkshopId && m.Id == note.MemberId
            select u.DisplayName)
            .SingleAsync(cancellationToken);
        return new JobNoteDto(note.Id, note.Body, note.MemberId, author, note.CreatedAt);
    }

    private async Task<Dictionary<Guid, JobAssigneeDto>> LoadAssigneesAsync(
        Guid workshopId,
        Guid[] memberIds,
        CancellationToken cancellationToken)
    {
        if (memberIds.Length == 0)
        {
            return [];
        }

        return await (
            from m in dbContext.WorkshopMembers.AsNoTracking()
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where m.WorkshopId == workshopId && memberIds.Contains(m.Id)
            select new JobAssigneeDto(m.Id, u.DisplayName, m.Role))
            .ToDictionaryAsync(a => a.MemberId, cancellationToken);
    }

    /// <summary>A job the caller may not see is reported as not found, the same as a job that does not exist.</summary>
    public static bool CanSee(WorkshopScope scope, Job job) => scope.SeesAllJobs || job.IsAssignedTo(scope.MemberId);

    /// <summary>Assignment changes are stored as member IDs and shown with the member's name.</summary>
    /// <summary>
    /// One recorded change as shown. History keeps amounts; a mechanic who cannot see prices reads a price change as
    /// "priceChanged" without the amounts, worked out when read so the owner's setting always applies.
    /// </summary>
    private static JobFieldChangeDto ToChangeDto(
        JobFieldChange change,
        Dictionary<Guid, JobAssigneeDto> assignees,
        bool hidePrices)
    {
        if (hidePrices && change.Field.EndsWith("Paise", StringComparison.Ordinal))
        {
            return new JobFieldChangeDto(PriceChangedField, null, "true");
        }

        if (change.Field != AssigneeField)
        {
            return new JobFieldChangeDto(change.Field, change.From, change.To);
        }

        return new JobFieldChangeDto(change.Field, NameOf(change.From), NameOf(change.To));

        string? NameOf(string? value) =>
            Guid.TryParse(value, out var id) && assignees.TryGetValue(id, out var member) ? member.DisplayName : value;
    }

    private static JobAssigneeDto? FindAssignee(Dictionary<Guid, JobAssigneeDto> assignees, Guid? memberId) =>
        memberId is { } id && assignees.TryGetValue(id, out var assignee) ? assignee : null;
}
