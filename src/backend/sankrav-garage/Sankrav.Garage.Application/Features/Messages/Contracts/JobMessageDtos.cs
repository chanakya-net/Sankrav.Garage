using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Messages.Contracts;

/// <summary>
/// StoppableUntil is set while a message about a delay or a cancellation has not left yet. It goes out at that time
/// unless staff stop it.
/// </summary>
public sealed record JobMessageDto(
    Guid Id,
    JobMessageKind Kind,
    JobMessageStatus Status,
    string? Outcome,
    string RecipientPhone,
    string RequestedByName,
    DateTimeOffset RequestedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StoppableUntil);

/// <summary>One message the job screen can offer. Blocked is null when the button may be pressed.</summary>
public sealed record JobMessageOptionDto(JobMessageKind Kind, JobMessageBlock? Blocked);

/// <summary>
/// RecipientPhone is where the next message would go; null when the number cannot get one. RecipientKey stands for
/// that number: the request returns it, so a number changed in between is noticed.
/// </summary>
public sealed record JobMessagesDto(
    bool Enabled,
    string? RecipientPhone,
    string? RecipientKey,
    IReadOnlyList<JobMessageOptionDto> Options,
    IReadOnlyList<JobMessageDto> Messages);
