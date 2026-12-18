using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Jobs.Contracts;

public sealed record JobIntakeDto(
    int? OdometerKm,
    int? FuelLevel,
    string? Complaint,
    string? RequestedWork,
    string? Belongings,
    string? ExistingDamage,
    long? RoughEstimatePaise = null);

public sealed record JobAssigneeDto(Guid MemberId, string DisplayName, WorkshopRole Role);

public sealed record JobNoteDto(Guid Id, string Body, Guid MemberId, string AuthorName, DateTimeOffset CreatedAt);

public sealed record JobSummaryDto(
    Guid Id,
    string JobNumber,
    JobMode Mode,
    JobWorkStatus WorkStatus,
    JobDelayReason DelayReason,
    int Revision,
    string CustomerName,
    string CustomerPhone,
    string RegistrationNumber,
    string? MakeModel,
    DateTimeOffset OpenedAt,
    DateOnly? ExpectedHandover,
    JobAssigneeDto? Assignee,
    bool IsAgeing,
    int DaysOpen);

public sealed record JobBookDto(string TimeZone, int AgeingAfterDays, IReadOnlyList<JobSummaryDto> Jobs);

public sealed record JobDetailDto(
    Guid Id,
    string JobNumber,
    JobMode Mode,
    JobWorkStatus WorkStatus,
    JobDelayReason DelayReason,
    int Revision,
    Guid CustomerId,
    Guid VehicleId,
    string CustomerName,
    string CustomerPhone,
    string? CustomerEmail,
    string RegistrationNumber,
    string? MakeModel,
    DateTimeOffset OpenedAt,
    DateTimeOffset UpdatedAt,
    DateOnly? ExpectedHandover,
    string TimeZone,
    JobIntakeDto Intake,
    JobAssigneeDto? Assignee,
    int? PreviousOdometerKm,
    IReadOnlyList<JobNoteDto> Notes,
    IReadOnlyList<JobWorkStatus> AllowedStatuses);

public sealed record JobFieldChangeDto(string Field, string? From, string? To);

public sealed record JobEventDto(
    Guid Id,
    JobEventKind Kind,
    IReadOnlyList<JobFieldChangeDto> Changes,
    Guid? MemberId,
    string? MemberName,
    DateTimeOffset At);

public sealed record OpenJobResult(JobDetailDto Job, bool Replayed);
