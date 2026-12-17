using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Jobs;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// The customer's side of online approval: open the page, pass the identity check, answer. The token is found with
/// only its hash set for row-level security; every later read runs in the request's workshop scope.
/// </summary>
internal sealed class PublicApprovalStore(GarageDbContext dbContext, DatabaseLockTimeouts lockTimeouts)
{
    private readonly PublicApprovalViews _views = new(dbContext);
    private readonly PublicApprovalAnswers _answers = new(dbContext);

    public async Task<PublicApprovalState> InspectAsync(
        string tokenHash,
        string? sessionHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var request = await FindAsync(tokenHash, track: false, cancellationToken);
        if (request is null)
        {
            await tx.CommitAsync(cancellationToken);
            return PublicApprovalViews.Neutral;
        }

        var hasSession = await _views.HasSessionAsync(request, sessionHash, now, cancellationToken);
        var state = await _views.StateAsync(request, hasSession, now, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return state;
    }

    public async Task<PublicVerifyResult> VerifyAsync(PublicVerifyInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var request = await FindAsync(input.TokenHash, track: true, cancellationToken);
        if (request is null)
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicVerifyResult(PublicApprovalViews.Neutral, false);
        }

        // Answered and replaced links take the identity check too (to show the answers or the "replaced" note);
        // anything else gets the neutral page without checking, so no answer reveals what happened to the link.
        if (PublicApprovalViews.StageOf(request, hasSession: false, input.Now) != PublicApprovalStage.NeedsIdentity)
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicVerifyResult(PublicApprovalViews.Neutral, false);
        }

        var result = input.Verify(request.Id, request.IdentityCheckHash)
            ? await OpenAsync(request, input, cancellationToken)
            : await RecordWrongDetailsAsync(request, input.Now, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<PublicDecisionResult> DecideAsync(PublicDecisionInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Brief, cancellationToken);
        var lookup = await FindAsync(input.TokenHash, track: false, cancellationToken);
        if (lookup is null)
        {
            await tx.CommitAsync(cancellationToken);
            return new PublicDecisionResult(PublicDecisionOutcome.Unavailable, PublicApprovalViews.Neutral);
        }

        // Job row first, then the request: the same order as every staff write, so the two never deadlock.
        var job = await dbContext.Jobs
            .Where(j => j.WorkshopId == lookup.WorkshopId && j.Id == lookup.JobId)
            .ForNoKeyUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);
        var request = await dbContext.ApprovalRequests
            .Where(r => r.WorkshopId == lookup.WorkshopId && r.Id == lookup.Id)
            .ForUpdate()
            .LockSingleOrDefaultAsync(dbContext, cancellationToken);

        // A resend that committed between the lookup and the lock gave the request a new token: this link is dead.
        if (job is null || request is null || !string.Equals(request.TokenHash, input.TokenHash, StringComparison.Ordinal))
        {
            await tx.RollbackAsync(cancellationToken);
            return new PublicDecisionResult(PublicDecisionOutcome.Unavailable, PublicApprovalViews.Neutral);
        }

        var result = await _answers.DecideLockedAsync(job, request, input, cancellationToken);
        await CommitOrRollbackAsync(tx, result.Outcome == PublicDecisionOutcome.Saved, cancellationToken);
        return result;
    }

    private static async Task CommitOrRollbackAsync(IDbContextTransaction tx, bool commit, CancellationToken cancellationToken)
    {
        if (commit)
        {
            await tx.CommitAsync(cancellationToken);
        }
        else
        {
            await tx.RollbackAsync(cancellationToken);
        }
    }

    private async Task<PublicVerifyResult> OpenAsync(
        ApprovalRequest request,
        PublicVerifyInput input,
        CancellationToken cancellationToken)
    {
        if (request.RecordOpened(input.Now))
        {
            dbContext.JobEvents.Add(JobEvent.RecordForJob(
                request.WorkshopId,
                request.JobId,
                JobEventKind.ApprovalRequestOpened,
                [],
                memberId: null,
                input.Now));
        }

        var session = ApprovalViewSession.Create(request.WorkshopId, request.Id, input.CandidateSession.Hash, input.Now);
        dbContext.ApprovalViewSessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken);
        var state = await _views.StateAsync(request, hasSession: true, input.Now, cancellationToken);
        return new PublicVerifyResult(state, false, input.CandidateSession.Plaintext, session.ExpiresAt);
    }

    /// <summary>
    /// Counts a wrong try. The fifth locks the link; a waiting request then alerts its sender and the workshop's
    /// advisers, managers and owner, who can send a new link.
    /// </summary>
    private async Task<PublicVerifyResult> RecordWrongDetailsAsync(
        ApprovalRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var wasWaiting = request.IsWaiting;
        if (!request.RecordFailedIdentityCheck(now))
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            var state = await _views.StateAsync(request, hasSession: false, now, cancellationToken);
            return new PublicVerifyResult(state, true);
        }

        dbContext.JobEvents.Add(JobEvent.RecordForJob(
            request.WorkshopId,
            request.JobId,
            JobEventKind.ApprovalRequestLocked,
            [],
            memberId: null,
            now));
        if (wasWaiting)
        {
            var recipients = await ApprovalAlerts.AdvisersAndUpAsync(dbContext, request.WorkshopId, cancellationToken);
            recipients.Add(request.SentBy);
            dbContext.StaffAlerts.AddRange(recipients.Distinct().Select(memberId => StaffAlert.Create(
                request.WorkshopId,
                request.JobId,
                memberId,
                StaffAlertKind.ApprovalRequestLocked,
                new StaffAlertDetails(RequestId: request.Id),
                now)));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new PublicVerifyResult(await _views.LockedNowAsync(request, cancellationToken), true);
    }

    /// <summary>Finds the request by its token hash, then switches the transaction to that workshop.</summary>
    private async Task<ApprovalRequest?> FindAsync(string tokenHash, bool track, CancellationToken cancellationToken)
    {
        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, string.Empty),
                (PostgresSessionSettings.ApprovalTokenHashSetting, tokenHash),
            ],
            cancellationToken);
        var found = await dbContext.ApprovalRequests
            .AsNoTracking()
            .Where(r => r.TokenHash == tokenHash)
            .Select(r => new { r.WorkshopId, r.Id })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return null;
        }

        await dbContext.SetLocalConfigsAsync(
            [
                (PostgresSessionSettings.WorkshopIdSetting, found.WorkshopId.ToString("D")),
                (PostgresSessionSettings.ApprovalTokenHashSetting, string.Empty),
            ],
            cancellationToken);
        var query = dbContext.ApprovalRequests.Where(r => r.WorkshopId == found.WorkshopId && r.Id == found.Id);
        var request = track
            ? await query.ForUpdate().LockSingleOrDefaultAsync(dbContext, cancellationToken)
            : await query.AsNoTracking().SingleOrDefaultAsync(cancellationToken);

        // Read again by ID (and, when tracked, locked): a resend in between gave the request a new token, so the
        // link the visitor holds is no longer the request's link.
        return request is not null && string.Equals(request.TokenHash, tokenHash, StringComparison.Ordinal) ? request : null;
    }
}
