using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Work.Abstractions;

public enum LineOperation
{
    Add = 1,
    Update = 2,
    Remove = 3,
}

/// <summary>A line as typed. With a favourite, the favourite's price is used and any typed price is ignored.</summary>
public sealed record JobLineDraft(
    JobLineKind Kind,
    string Description,
    string? ReasonNeeded,
    string? ImpactIfNotDone,
    string Unit,
    decimal Quantity,
    long? UnitPricePaise,
    Guid? FavouriteId);

public sealed record LineChangeInput(
    WorkshopScope Scope,
    Guid JobId,
    int ExpectedRevision,
    LineOperation Operation,
    Guid? LineId,
    JobLineDraft? Draft,
    DateTimeOffset Now);

public sealed record RecordWorkEntryInput(
    WorkshopScope Scope,
    Guid JobId,
    WorkEntryInput Entry,
    bool ConfirmDeclined,
    DateTimeOffset Now);

public sealed record CreateWorkDocumentInput(
    WorkshopScope Scope,
    Guid JobId,
    int ExpectedRevision,
    Guid RequestKey,
    string RequestFingerprint,
    string Language,
    DateTimeOffset Now);

public sealed record CompletionRequestDetails(string? DifferenceReason, string? ExternalBillNumber);

public sealed record CompleteJobInput(CreateWorkDocumentInput Document, CompletionRequestDetails Details);

public sealed record DeliverJobInput(
    WorkshopScope Scope,
    Guid JobId,
    int ExpectedRevision,
    string? ExternalBillNumber,
    DateTimeOffset Now);

public sealed record ItemDecisionInput(Guid JobLineId, ApprovalLineDecision Decision, string? Note);

public sealed record RecordStaffApprovalInput(
    WorkshopScope Scope,
    Guid DocumentId,
    string ApprovedByName,
    ApprovalMethod Method,
    string? EvidenceNote,
    IReadOnlyList<ItemDecisionInput> Items,
    DateTimeOffset Now);

/// <summary>A frozen estimate or completion version, returned so the handler can render and store its PDF.</summary>
public sealed record CreatedWorkDocumentRecord(
    DocumentVersion Version,
    FrozenDocumentContent Content,
    string CreatedByName,
    bool Replayed,
    JobWorkDto Work);

public sealed record DeliveredJobRecord(JobWorkDto Work, CreatedWorkDocumentRecord? NewCompletion);

public interface IJobWorkPersistence
{
    Task<ErrorOr<JobWorkDto>> GetWorkAsync(WorkshopScope scope, Guid jobId, CancellationToken cancellationToken);

    Task<ErrorOr<JobWorkDto>> ChangeLineAsync(LineChangeInput input, CancellationToken cancellationToken);

    Task<ErrorOr<JobWorkDto>> RecordWorkEntryAsync(RecordWorkEntryInput input, CancellationToken cancellationToken);

    Task<ErrorOr<CreatedWorkDocumentRecord>> CreateEstimateAsync(
        CreateWorkDocumentInput input,
        CancellationToken cancellationToken);

    Task<ErrorOr<CreatedWorkDocumentRecord>> CompleteAsync(CompleteJobInput input, CancellationToken cancellationToken);

    Task<ErrorOr<DeliveredJobRecord>> DeliverAsync(DeliverJobInput input, CancellationToken cancellationToken);

    Task<ErrorOr<JobWorkDto>> RecordStaffApprovalAsync(
        RecordStaffApprovalInput input,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<FavouriteDto>> ListFavouritesAsync(WorkshopScope scope, CancellationToken cancellationToken);

    Task<ErrorOr<FavouriteDto>> SaveFavouriteAsync(
        WorkshopScope scope,
        Guid? favouriteId,
        JobLineInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ErrorOr<Success>> RemoveFavouriteAsync(
        WorkshopScope scope,
        Guid favouriteId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<WorkSettingsDto> GetWorkSettingsAsync(Guid workshopId, CancellationToken cancellationToken);

    Task<ErrorOr<WorkSettingsDto>> UpdateWorkSettingsAsync(
        Guid workshopId,
        WorkSettingsDto settings,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
