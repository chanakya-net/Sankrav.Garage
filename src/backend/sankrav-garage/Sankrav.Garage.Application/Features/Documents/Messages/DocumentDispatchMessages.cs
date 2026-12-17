using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Documents.Messages;

public sealed record DispatchDocumentAccessCodeEmailMessage(
    Guid WorkshopId,
    Guid LinkId,
    string ExpectedAccessCodeHash,
    DocumentAccessCodeEmailMessage Email,
    int Attempt = 1)
{
    public override string ToString() => nameof(DispatchDocumentAccessCodeEmailMessage);
}

public sealed record RenderDocumentPdfMessage(Guid WorkshopId, Guid DocumentId)
{
    public override string ToString() => nameof(RenderDocumentPdfMessage);
}

public sealed partial class DocumentDispatchHandler(
    IAuthEmailSender emailSender,
    IDocumentPersistence persistence,
    IDocumentAccessCodePrimitives codePrimitives,
    IDocumentBlobStore blobStore,
    IDocumentRenderer renderer,
    IMessageBus bus,
    TimeProvider timeProvider,
    ILogger<DocumentDispatchHandler> logger)
{
    public async Task Handle(DispatchDocumentAccessCodeEmailMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var delays = codePrimitives.EmailRetryDelays;
        var totalAttempts = delays.Count + 1;

        try
        {
            await emailSender.SendDocumentAccessCodeAsync(command.Email, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCodeEmailAttemptFailed(logger, command.Attempt, totalAttempts, ex.GetType().Name);
            if (command.Attempt <= delays.Count)
            {
                var delay = delays[command.Attempt - 1];
                await bus.ScheduleAsync(command with { Attempt = command.Attempt + 1 }, delay);
                return;
            }

            await RecordEmailStatusSafeAsync(command, succeeded: false, cancellationToken);
            return;
        }

        await RecordEmailStatusSafeAsync(command, succeeded: true, cancellationToken);
    }

    public async Task Handle(RenderDocumentPdfMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            var loaded = await persistence.LoadDocumentForBackgroundPdfAsync(
                command.WorkshopId,
                command.DocumentId,
                cancellationToken);
            if (loaded is null)
            {
                return;
            }

            await DocumentPdfHelper.RenderAndStoreAsync(loaded, blobStore, renderer, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogBackgroundPdfFailed(logger, ex.GetType().Name);
        }
    }

    private async Task RecordEmailStatusSafeAsync(
        DispatchDocumentAccessCodeEmailMessage command,
        bool succeeded,
        CancellationToken cancellationToken)
    {
        try
        {
            await persistence.RecordCodeEmailResultAsync(
                command.WorkshopId,
                command.LinkId,
                command.ExpectedAccessCodeHash,
                succeeded,
                timeProvider.GetUtcNow(),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCodeEmailStatusRecordFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Document access code email attempt {Attempt}/{MaxAttempts} failed with {FailureType}.")]
    private static partial void LogCodeEmailAttemptFailed(ILogger logger, int attempt, int maxAttempts, string failureType);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Recording document access code email status failed with {FailureType}.")]
    private static partial void LogCodeEmailStatusRecordFailed(ILogger logger, string failureType);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Background document PDF render failed with {FailureType}.")]
    private static partial void LogBackgroundPdfFailed(ILogger logger, string failureType);
}
