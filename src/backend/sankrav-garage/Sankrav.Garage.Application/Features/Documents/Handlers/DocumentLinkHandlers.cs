using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Documents;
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
    string? RecipientEmail,
    int ExpiresInDays,
    int? DeleteAfterDeliveryDays,
    bool SaveEmailToCustomer = true);

public sealed class CreateDocumentLinkCommandValidator : AbstractValidator<CreateDocumentLinkCommand>
{
    public CreateDocumentLinkCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.RecipientEmail).MaximumLength(Customer.EmailMaxLength);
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
        var codes = codePrimitives.CreateAccessCodes(linkId);
        var created = await persistence.CreateLinkAsync(
            new CreateDocumentLinkPersistenceInput(
                scope.Value,
                command.DocumentId,
                linkId,
                token.Hash,
                command.RecipientEmail,
                codes.Hashes,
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
        var now = timeProvider.GetUtcNow();
        await bus.PublishAsync(DocumentCodeDispatch.For(scope.Value, record, codes, now));
        var linkMessage = DocumentCodeDispatch.ForLink(scope.Value, record, token.Plaintext, now);
        if (linkMessage is not null)
        {
            await bus.PublishAsync(linkMessage);
        }

        return new CreatedDocumentLinkDto(
            record.Link.Id,
            record.Link.DocumentId,
            codePrimitives.BuildPublicLinkUrl(token.Plaintext),
            record.Link.RecipientEmailMasked,
            record.Link.CodeEmailStatus,
            record.Link.ExpiresAt,
            record.Link.DeleteAfterDeliveryDays,
            record.Link.EndsAt,
            record.Link.CreatedAt)
        {
            LinkSentByWhatsApp = linkMessage is not null,
        };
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

        var isCopy = string.Equals(command.Channel, "copy", StringComparison.OrdinalIgnoreCase);
        return await persistence.RecordLinkSharedAsync(
            scope.Value,
            command.LinkId,
            isCopy ? "copy" : "share",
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

        var codes = codePrimitives.CreateAccessCodes(command.LinkId);
        var resent = await persistence.ResendAccessCodeAsync(
            scope.Value,
            command.LinkId,
            codes.Hashes,
            timeProvider.GetUtcNow(),
            cancellationToken);
        if (resent.IsError)
        {
            return resent.Errors;
        }

        var record = resent.Value;
        await bus.PublishAsync(DocumentCodeDispatch.For(scope.Value, record, codes, timeProvider.GetUtcNow()));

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
