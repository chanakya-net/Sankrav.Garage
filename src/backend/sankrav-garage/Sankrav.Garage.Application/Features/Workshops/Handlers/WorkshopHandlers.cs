using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Features.Workshops.Handlers;

public sealed record CreateWorkshopCommand(
    string Name,
    string Phone,
    string Address,
    string? TimeZone = null,
    string? DocumentLanguage = null,
    int? JobAgeingDays = null)
{
    /// <summary>Optional key from the phone. Same signed-in user, key and content replays the first result.</summary>
    public Guid? RequestKey { get; init; }
}

public sealed class CreateWorkshopCommandValidator : AbstractValidator<CreateWorkshopCommand>
{
    public CreateWorkshopCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(32);
        RuleFor(x => x.Address).NotEmpty().MaximumLength(500);
        RuleFor(x => x.TimeZone).MaximumLength(64).When(x => !string.IsNullOrWhiteSpace(x.TimeZone));
        RuleFor(x => x.DocumentLanguage).MaximumLength(16).When(x => !string.IsNullOrWhiteSpace(x.DocumentLanguage));
        RuleFor(x => x.JobAgeingDays)
            .InclusiveBetween(1, Workshop.MaxJobAgeingDays)
            .When(x => x.JobAgeingDays.HasValue);
        RuleFor(x => x.RequestKey).NotEqual(Guid.Empty).When(x => x.RequestKey.HasValue);
    }
}

public sealed class CreateWorkshopCommandHandler(
    IWorkshopPersistence persistence,
    ICurrentStaffContext currentStaff,
    IOpaqueTokenPrimitives tokens,
    IAccessTokenIssuer tokenIssuer,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(14);

    public async Task<ErrorOr<CreateWorkshopResult>> Handle(
        CreateWorkshopCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!currentStaff.IsAuthenticated)
        {
            return GarageErrors.Auth.Unauthorized;
        }

        var now = timeProvider.GetUtcNow();
        var profile = new WorkshopProfileInput(
            command.Name,
            command.Phone,
            command.Address,
            command.TimeZone,
            command.DocumentLanguage,
            command.JobAgeingDays);

        var workshopResult = Workshop.Create(Guid.NewGuid(), profile, now);
        if (workshopResult.IsError)
        {
            return workshopResult.Errors;
        }

        // A new refresh token is made for every request, replays included, so a session is never stored or reused.
        var refreshToken = tokens.CreateToken();
        var created = await persistence.CreateWorkshopWithOwnerAsync(
            new CreateWorkshopPersistenceInput(
                currentStaff.StaffUserId,
                workshopResult.Value,
                refreshToken.Hash,
                now.Add(RefreshLifetime),
                now)
            {
                SessionId = currentStaff.SessionId,
                RequestKey = ToRequestKey(command.RequestKey, workshopResult.Value),
            },
            cancellationToken);

        if (created.IsError)
        {
            return created.Errors;
        }

        var workshopDto = WorkshopDtoMapper.ToDto(created.Value.Workshop);
        var sessionDto = AuthResponseFactory.Create(created.Value.Session, refreshToken.Plaintext, tokenIssuer, now);
        return new CreateWorkshopResult(new CreateWorkshopResponse(workshopDto, sessionDto), created.Value.Replayed);
    }

    /// <summary>
    /// Fingerprints the profile as the workshop would store it (trimmed, defaults applied), so a retry that differs
    /// only in surrounding spaces or an omitted default still replays.
    /// </summary>
    public static WorkshopRequestKey? ToRequestKey(Guid? key, Workshop workshop)
    {
        ArgumentNullException.ThrowIfNull(workshop);
        if (key is not { } value)
        {
            return null;
        }

        var content = new WorkshopFingerprintContent(
            workshop.Name,
            workshop.Phone,
            workshop.Address,
            workshop.TimeZone,
            workshop.DocumentLanguage,
            workshop.JobAgeingDays);
        return new WorkshopRequestKey(value, RequestFingerprint.Compute(RequestKeyScopes.CreateWorkshop, content));
    }

    private sealed record WorkshopFingerprintContent(
        string Name,
        string Phone,
        string Address,
        string TimeZone,
        string DocumentLanguage,
        int JobAgeingDays);
}

public sealed record GetWorkshopQuery(Guid WorkshopId);

public sealed class GetWorkshopQueryHandler(IWorkshopPersistence persistence)
{
    public async Task<ErrorOr<WorkshopDto>> Handle(GetWorkshopQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var workshop = await persistence.GetWorkshopAsync(query.WorkshopId, cancellationToken);
        if (workshop is null)
        {
            return GarageErrors.Workshop.NotFound;
        }

        return WorkshopDtoMapper.ToDto(workshop);
    }
}

public sealed record UpdateWorkshopCommand(
    Guid WorkshopId,
    string Name,
    string Phone,
    string Address,
    string? TimeZone = null,
    string? DocumentLanguage = null,
    int? JobAgeingDays = null);

public sealed class UpdateWorkshopCommandValidator : AbstractValidator<UpdateWorkshopCommand>
{
    public UpdateWorkshopCommandValidator()
    {
        RuleFor(x => x.WorkshopId).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(32);
        RuleFor(x => x.Address).NotEmpty().MaximumLength(500);
        RuleFor(x => x.TimeZone).MaximumLength(64).When(x => !string.IsNullOrWhiteSpace(x.TimeZone));
        RuleFor(x => x.DocumentLanguage).MaximumLength(16).When(x => !string.IsNullOrWhiteSpace(x.DocumentLanguage));
        RuleFor(x => x.JobAgeingDays)
            .InclusiveBetween(1, Workshop.MaxJobAgeingDays)
            .When(x => x.JobAgeingDays.HasValue);
    }
}

public sealed class UpdateWorkshopCommandHandler(
    IWorkshopPersistence persistence,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<WorkshopDto>> Handle(
        UpdateWorkshopCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = timeProvider.GetUtcNow();
        var profile = new WorkshopProfileInput(
            command.Name,
            command.Phone,
            command.Address,
            command.TimeZone,
            command.DocumentLanguage,
            command.JobAgeingDays);

        var updated = await persistence.UpdateWorkshopAsync(command.WorkshopId, profile, now, cancellationToken);
        if (updated.IsError)
        {
            return updated.Errors;
        }

        return WorkshopDtoMapper.ToDto(updated.Value);
    }
}

public static class WorkshopDtoMapper
{
    public static WorkshopDto ToDto(Workshop workshop)
    {
        ArgumentNullException.ThrowIfNull(workshop);
        return new WorkshopDto(
            workshop.Id,
            workshop.Name,
            workshop.Phone,
            workshop.Address,
            workshop.TimeZone,
            workshop.DocumentLanguage,
            workshop.CreatedAt,
            workshop.JobAgeingDays);
    }
}
