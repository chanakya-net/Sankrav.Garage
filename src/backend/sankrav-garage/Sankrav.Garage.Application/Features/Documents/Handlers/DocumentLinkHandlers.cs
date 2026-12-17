using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Documents.Messages;
using Sankrav.Garage.Domain.Entities;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Documents.Handlers;

public sealed record GetWorkshopDocumentSettingsQuery;

public sealed class GetWorkshopDocumentSettingsQueryHandler(
    IDocumentPersistence persistence,
    ICurrentStaffContext currentStaff)
{
    public async Task<ErrorOr<WorkshopDocumentSettingsDto>> Handle(
        GetWorkshopDocumentSettingsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.GetSettingsAsync(scope.Value.WorkshopId, cancellationToken);
    }
}

public sealed record UpdateWorkshopDocumentSettingsCommand(
    int LinkDefaultDays,
    bool DeleteAfterDeliveryDefault,
    int DeleteAfterDeliveryDays);

public sealed class UpdateWorkshopDocumentSettingsCommandValidator
    : AbstractValidator<UpdateWorkshopDocumentSettingsCommand>
{
    public UpdateWorkshopDocumentSettingsCommandValidator()
    {
        RuleFor(x => x.LinkDefaultDays)
            .InclusiveBetween(WorkshopDocumentSettings.MinLinkDays, WorkshopDocumentSettings.MaxLinkDays);
        RuleFor(x => x.DeleteAfterDeliveryDays)
            .InclusiveBetween(WorkshopDocumentSettings.MinLinkDays, WorkshopDocumentSettings.MaxLinkDays);
    }
}

public sealed class UpdateWorkshopDocumentSettingsCommandHandler(
    IDocumentPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<WorkshopDocumentSettingsDto>> Handle(
        UpdateWorkshopDocumentSettingsCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.UpdateSettingsAsync(
            scope.Value.WorkshopId,
            command.LinkDefaultDays,
            command.DeleteAfterDeliveryDefault,
            command.DeleteAfterDeliveryDays,
            timeProvider.GetUtcNow(),
            cancellationToken);
    }
}

public sealed record CreateDocumentLinkCommand(
    Guid DocumentId,
    string RecipientEmail,
    int ExpiresInDays,
    int? DeleteAfterDeliveryDays,
    bool SaveEmailToCustomer = true);

public sealed class CreateDocumentLinkCommandValidator : AbstractValidator<CreateDocumentLinkCommand>
{
    public CreateDocumentLinkCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.RecipientEmail).NotEmpty().MaximumLength(Customer.EmailMaxLength);
        RuleFor(x => x.ExpiresInDays)
            .InclusiveBetween(DocumentLink.MinLifetimeDays, DocumentLink.MaxLifetimeDays);
        RuleFor(x => x.DeleteAfterDeliveryDays)
            .InclusiveBetween(DocumentLink.MinLifetimeDays, DocumentLink.MaxLifetimeDays)
            .When(x => x.DeleteAfterDeliveryDays.HasValue);
    }
}

public sealed class CreateDocumentLinkCommandHandler(
    IDocumentPersistence persistence,
    IOpaqueTokenPrimitives tokenPrimitives,
    IDocumentAccessCodePrimitives codePrimitives,
    IMessageBus bus,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    private const int ShareTokenBytes = 32;

    public async Task<ErrorOr<CreatedDocumentLinkDto>> Handle(
        CreateDocumentLinkCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var linkId = Guid.NewGuid();
        var token = tokenPrimitives.CreateToken(ShareTokenBytes);
        var accessCode = codePrimitives.CreateAccessCode(linkId);
        var created = await persistence.CreateLinkAsync(
            new CreateDocumentLinkPersistenceInput(
                scope.Value,
                command.DocumentId,
                linkId,
                token.Hash,
                command.RecipientEmail,
                accessCode.HmacHashHex,
                command.ExpiresInDays,
                command.DeleteAfterDeliveryDays,
                timeProvider.GetUtcNow(),
                command.SaveEmailToCustomer),
            cancellationToken);
        if (created.IsError)
        {
            return created.Errors;
        }

        var record = created.Value;
        await bus.PublishAsync(new DispatchDocumentAccessCodeEmailMessage(
            record.Link.WorkshopId,
            record.Link.Id,
            accessCode.HmacHashHex,
            new DocumentAccessCodeEmailMessage(
                record.RecipientEmail,
                record.WorkshopName,
                accessCode.FormattedCode,
                record.Link.EndsAt,
                record.WorkshopTimeZone,
                record.DocumentLanguage)));

        return new CreatedDocumentLinkDto(
            record.Link.Id,
            record.Link.DocumentId,
            codePrimitives.BuildPublicLinkUrl(token.Plaintext),
            record.Link.RecipientEmailMasked,
            record.Link.CodeEmailStatus,
            record.Link.ExpiresAt,
            record.Link.DeleteAfterDeliveryDays,
            record.Link.EndsAt,
            record.Link.CreatedAt);
    }
}

public sealed record RecordDocumentLinkSharedCommand(Guid LinkId, string Channel = "share");

public sealed class RecordDocumentLinkSharedCommandHandler(
    IDocumentPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<Success>> Handle(
        RecordDocumentLinkSharedCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.RecordLinkSharedAsync(
            scope.Value,
            command.LinkId,
            command.Channel,
            timeProvider.GetUtcNow(),
            cancellationToken);
    }
}

public sealed record ResendDocumentAccessCodeCommand(Guid LinkId);

public sealed class ResendDocumentAccessCodeCommandHandler(
    IDocumentPersistence persistence,
    IDocumentAccessCodePrimitives codePrimitives,
    IMessageBus bus,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<ResendAccessCodeResultDto>> Handle(
        ResendDocumentAccessCodeCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var accessCode = codePrimitives.CreateAccessCode(command.LinkId);
        var resent = await persistence.ResendAccessCodeAsync(
            scope.Value,
            command.LinkId,
            accessCode.HmacHashHex,
            timeProvider.GetUtcNow(),
            cancellationToken);
        if (resent.IsError)
        {
            return resent.Errors;
        }

        var record = resent.Value;
        await bus.PublishAsync(new DispatchDocumentAccessCodeEmailMessage(
            record.Link.WorkshopId,
            record.Link.Id,
            accessCode.HmacHashHex,
            new DocumentAccessCodeEmailMessage(
                record.RecipientEmail,
                record.WorkshopName,
                accessCode.FormattedCode,
                record.Link.EndsAt,
                record.WorkshopTimeZone,
                record.DocumentLanguage)));

        return new ResendAccessCodeResultDto(
            record.Link.Id,
            record.Link.RecipientEmailMasked,
            record.Link.CodeEmailStatus);
    }
}

public sealed record RevokeDocumentLinkCommand(Guid LinkId);

public sealed class RevokeDocumentLinkCommandHandler(
    IDocumentPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<Success>> Handle(
        RevokeDocumentLinkCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        return await persistence.RevokeLinkAsync(scope.Value, command.LinkId, timeProvider.GetUtcNow(), cancellationToken);
    }
}
