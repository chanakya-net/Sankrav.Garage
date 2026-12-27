using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Stage 5 work persistence. Every write locks the job row FOR NO KEY UPDATE first, so the approval state stored on
/// the job is worked out from the same data the change saw. Lines and approvals raise the revision; work entries,
/// like notes, do not.
/// </summary>
public sealed class JobWorkPersistence(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    IDocumentPersistence documents,
    JobMessageTriggers messages,
    ApprovalMessageLookup whatsApp) : IJobWorkPersistence
{
    private readonly WorkLineStore _lines = new(dbContext, lockTimeouts, whatsApp);
    private readonly WorkDocumentStore _documents = new(dbContext, lockTimeouts, documents, messages, whatsApp);
    private readonly WorkApprovalStore _approvals = new(dbContext, lockTimeouts, whatsApp);
    private readonly WorkSettingsStore _settings = new(dbContext, lockTimeouts, whatsApp);

    public Task<ErrorOr<JobWorkDto>> GetWorkAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken) =>
        _lines.GetWorkAsync(scope, jobId, cancellationToken);

    public Task<ErrorOr<JobWorkDto>> ChangeLineAsync(LineChangeInput input, CancellationToken cancellationToken) =>
        _lines.ChangeLineAsync(input, cancellationToken);

    public Task<ErrorOr<JobWorkDto>> RecordWorkEntryAsync(RecordWorkEntryInput input, CancellationToken cancellationToken) =>
        _lines.RecordWorkEntryAsync(input, cancellationToken);

    public Task<ErrorOr<CreatedWorkDocumentRecord>> CreateEstimateAsync(
        CreateWorkDocumentInput input,
        CancellationToken cancellationToken) =>
        _documents.CreateEstimateAsync(input, cancellationToken);

    public Task<ErrorOr<CreatedWorkDocumentRecord>> CompleteAsync(CompleteJobInput input, CancellationToken cancellationToken) =>
        _documents.CompleteAsync(input, cancellationToken);

    public Task<ErrorOr<JobWorkDto>> DeliverAsync(DeliverJobInput input, CancellationToken cancellationToken) =>
        _documents.DeliverAsync(input, cancellationToken);

    public Task<ErrorOr<JobWorkDto>> RecordStaffApprovalAsync(
        RecordStaffApprovalInput input,
        CancellationToken cancellationToken) =>
        _approvals.RecordStaffApprovalAsync(input, cancellationToken);

    public Task<IReadOnlyList<FavouriteDto>> ListFavouritesAsync(WorkshopScope scope, CancellationToken cancellationToken) =>
        _settings.ListFavouritesAsync(scope, cancellationToken);

    public Task<ErrorOr<FavouriteDto>> SaveFavouriteAsync(
        WorkshopScope scope,
        Guid? favouriteId,
        JobLineInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _settings.SaveFavouriteAsync(scope, favouriteId, input, now, cancellationToken);

    public Task<ErrorOr<Success>> RemoveFavouriteAsync(
        WorkshopScope scope,
        Guid favouriteId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _settings.RemoveFavouriteAsync(scope, favouriteId, now, cancellationToken);

    public Task<WorkSettingsDto> GetWorkSettingsAsync(Guid workshopId, CancellationToken cancellationToken) =>
        _settings.GetWorkSettingsAsync(workshopId, cancellationToken);

    public Task<ErrorOr<WorkSettingsDto>> UpdateWorkSettingsAsync(
        Guid workshopId,
        WorkSettingsDto settings,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _settings.UpdateWorkSettingsAsync(workshopId, settings, now, cancellationToken);
}
