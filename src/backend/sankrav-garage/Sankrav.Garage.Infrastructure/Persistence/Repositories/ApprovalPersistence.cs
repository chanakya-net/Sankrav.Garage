using ErrorOr;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Online approval: staff sending, the customer's page, expiry and in-app alerts.</summary>
public sealed class ApprovalPersistence(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts) : IApprovalPersistence
{
    private readonly ApprovalSendStore _send = new(dbContext, lockTimeouts);
    private readonly PublicApprovalStore _public = new(dbContext, lockTimeouts);
    private readonly ApprovalMaintenanceStore _maintenance = new(dbContext, lockTimeouts);

    public Task<ErrorOr<SentApprovalRecord>> SendAsync(SendApprovalInput input, CancellationToken cancellationToken) =>
        _send.SendAsync(input, cancellationToken);

    public Task<ErrorOr<SentApprovalRecord>> ResendAsync(ResendApprovalInput input, CancellationToken cancellationToken) =>
        _send.ResendAsync(input, cancellationToken);

    public Task<ErrorOr<JobWorkDto>> CancelAsync(
        WorkshopScope scope,
        Guid requestId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _send.CancelAsync(scope, requestId, now, cancellationToken);

    public Task RecordEmailResultAsync(
        Guid workshopId,
        Guid requestId,
        string expectedTokenHash,
        bool succeeded,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _send.RecordEmailResultAsync(workshopId, requestId, expectedTokenHash, succeeded, now, cancellationToken);

    public Task<PublicApprovalState> InspectAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _public.InspectAsync(tokenHash, sessionHash, now, cancellationToken);

    public Task<PublicVerifyResult> VerifyAsync(PublicVerifyInput input, CancellationToken cancellationToken) =>
        _public.VerifyAsync(input, cancellationToken);

    public Task<PublicDecisionResult> DecideAsync(PublicDecisionInput input, CancellationToken cancellationToken) =>
        _public.DecideAsync(input, cancellationToken);

    public Task<int> ExpireDueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        _maintenance.ExpireDueAsync(now, cancellationToken);

    public Task<int> FailStaleQueuedEmailsAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        _maintenance.FailStaleQueuedEmailsAsync(now, cancellationToken);

    public Task<StaffAlertsDto> ListAlertsAsync(WorkshopScope scope, CancellationToken cancellationToken) =>
        _maintenance.ListAlertsAsync(scope, cancellationToken);

    public Task<ErrorOr<Success>> MarkAlertReadAsync(
        WorkshopScope scope,
        Guid? alertId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _maintenance.MarkAlertReadAsync(scope, alertId, now, cancellationToken);
}
