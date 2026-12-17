using ErrorOr;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Documents.Messages;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Work;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Work.Handlers;

public sealed record WorkDocumentResult(DocumentVersionDto Document, bool Replayed, JobWorkDto Work);

public sealed record CreateEstimateCommand(Guid JobId, int ExpectedRevision, Guid RequestKey, string? Language)
    : IRevisionedJobCommand;

public sealed class CreateEstimateCommandValidator : AbstractValidator<CreateEstimateCommand>
{
    public CreateEstimateCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.RequestKey).NotEmpty();
        RuleFor(x => x.Language).MaximumLength(16);
    }
}

public sealed record CompleteJobCommand(
    Guid JobId,
    int ExpectedRevision,
    Guid RequestKey,
    string? Language,
    string? DifferenceReason,
    string? ExternalBillNumber) : IRevisionedJobCommand;

public sealed class CompleteJobCommandValidator : AbstractValidator<CompleteJobCommand>
{
    public CompleteJobCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.RequestKey).NotEmpty();
        RuleFor(x => x.Language).MaximumLength(16);
        RuleFor(x => x.DifferenceReason).MaximumLength(CompletionBuilder.DifferenceReasonMaxLength);
        RuleFor(x => x.ExternalBillNumber).MaximumLength(CompletionBuilder.BillNumberMaxLength);
    }
}

public sealed record DeliverJobCommand(Guid JobId, int ExpectedRevision, string? ExternalBillNumber) : IRevisionedJobCommand;

public sealed class DeliverJobCommandValidator : AbstractValidator<DeliverJobCommand>
{
    public DeliverJobCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.ExternalBillNumber).MaximumLength(CompletionBuilder.BillNumberMaxLength);
    }
}

/// <summary>
/// Freezes estimates and completion summaries as document versions, then renders their PDF straight away.
/// A failed render is retried in the background, exactly like intake receipts.
/// </summary>
public sealed partial class WorkDocumentCommandHandler(
    IJobWorkPersistence persistence,
    IDocumentBlobStore blobStore,
    IDocumentRenderer renderer,
    IMessageBus bus,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider,
    ILogger<WorkDocumentCommandHandler> logger)
{
    public async Task<ErrorOr<WorkDocumentResult>> Handle(CreateEstimateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var input = BuildInput(command.JobId, command.ExpectedRevision, command.RequestKey, command.Language, out var error);
        if (input is null)
        {
            return error;
        }

        // A new version becomes what the customer is asked about (and replaces any live link's version), so a mechanic
        // who cannot see prices cannot make one, exactly as they cannot send one.
        var allowed = await WorkPriceAccess.EnsureSeesPricesAsync(persistence, input.Scope, cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        var fingerprint = RequestFingerprint.Compute(
            RequestKeyScopes.CreateEstimate,
            new { command.JobId, command.ExpectedRevision, input.Language });
        var created = await persistence.CreateEstimateAsync(input with { RequestFingerprint = fingerprint }, cancellationToken);
        return created.IsError ? created.Errors : await RenderAsync(created.Value, cancellationToken);
    }

    public async Task<ErrorOr<WorkDocumentResult>> Handle(CompleteJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var input = BuildInput(command.JobId, command.ExpectedRevision, command.RequestKey, command.Language, out var error);
        if (input is null)
        {
            return error;
        }

        var fingerprint = RequestFingerprint.Compute(
            RequestKeyScopes.CompleteJob,
            new { command.JobId, command.ExpectedRevision, input.Language, command.DifferenceReason, command.ExternalBillNumber });
        var created = await persistence.CompleteAsync(
            new CompleteJobInput(
                input with { RequestFingerprint = fingerprint },
                new CompletionRequestDetails(command.DifferenceReason, command.ExternalBillNumber)),
            cancellationToken);
        return created.IsError ? created.Errors : await RenderAsync(created.Value, cancellationToken);
    }

    public async Task<ErrorOr<JobWorkDto>> Handle(DeliverJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var delivered = await persistence.DeliverAsync(
            new DeliverJobInput(scope.Value, command.JobId, command.ExpectedRevision, command.ExternalBillNumber, timeProvider.GetUtcNow()),
            cancellationToken);
        if (delivered.IsError)
        {
            return delivered.Errors;
        }

        if (delivered.Value.NewCompletion is { } completion)
        {
            await RenderAsync(completion, cancellationToken);
        }

        return delivered.Value.Work;
    }

    private CreateWorkDocumentInput? BuildInput(
        Guid jobId,
        int expectedRevision,
        Guid requestKey,
        string? requestedLanguage,
        out Error error)
    {
        error = default;
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            error = scope.FirstError;
            return null;
        }

        var raw = string.IsNullOrWhiteSpace(requestedLanguage) ? DocumentLanguages.Default : requestedLanguage;
        if (!DocumentLanguages.TryNormalize(raw, out var language))
        {
            error = GarageErrors.Document.InvalidLanguage;
            return null;
        }

        return new CreateWorkDocumentInput(
            scope.Value,
            jobId,
            expectedRevision,
            requestKey,
            string.Empty,
            language,
            timeProvider.GetUtcNow());
    }

    private async Task<ErrorOr<WorkDocumentResult>> RenderAsync(
        CreatedWorkDocumentRecord record,
        CancellationToken cancellationToken)
    {
        var version = record.Version;
        var pdfReady = false;
        try
        {
            var key = DocumentBlobKeys.Pdf(version.WorkshopId, version.JobId, version.Id);
            pdfReady = record.Replayed && await blobStore.ExistsAsync(key, cancellationToken);
            if (!pdfReady)
            {
                await DocumentPdfHelper.RenderAndStoreAsync(
                    new LoadedDocumentForPdf(version, record.Content, []),
                    blobStore,
                    renderer,
                    null,
                    cancellationToken);
                pdfReady = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogInitialPdfRenderFailed(logger, ex.GetType().Name);
            await bus.PublishAsync(new RenderDocumentPdfMessage(version.WorkshopId, version.Id));
        }

        var dto = DocumentVersionDto.From(version, record.Content, 0, pdfReady, record.CreatedByName, []);
        if (!record.Work.Permissions.CanSeePrices)
        {
            dto = dto with { Estimate = null, Completion = null };
        }

        return new WorkDocumentResult(dto, record.Replayed, record.Work);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Initial work document PDF render failed with {FailureType}; queued retry.")]
    private static partial void LogInitialPdfRenderFailed(ILogger logger, string failureType);
}
