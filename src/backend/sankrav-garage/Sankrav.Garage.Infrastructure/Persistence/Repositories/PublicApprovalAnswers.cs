using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Saves the customer's answer once the job and request rows are locked. The first answer wins; a second one, from
/// another tab or after staff recorded an answer, sees "already answered".
/// </summary>
internal sealed class PublicApprovalAnswers(GarageDbContext dbContext)
{
    private readonly PublicApprovalViews _views = new(dbContext);

    public async Task<PublicDecisionResult> DecideLockedAsync(
        Job job,
        ApprovalRequest request,
        PublicDecisionInput input,
        CancellationToken cancellationToken)
    {
        // The session is checked before anything about the request's state, so a post without a passed identity
        // check learns no more than the page itself shows.
        var hasSession = await _views.HasSessionAsync(request, input.SessionHash, input.Now, cancellationToken);
        if (!hasSession)
        {
            var before = PublicApprovalViews.StageOf(request, hasSession: false, input.Now);
            var outcome = before == PublicApprovalStage.NeedsIdentity
                ? PublicDecisionOutcome.SessionRequired
                : PublicDecisionOutcome.Unavailable;
            return await ResultAsync(outcome, request, false, input, cancellationToken);
        }

        // The link's own state comes first: a cancelled, expired or locked link is the neutral page (404) and a
        // replaced one says so (410), whether or not staff have recorded an answer meanwhile. Only a link that is still
        // live (waiting or answered) can be "already answered" (409), so the reply never says more than the page.
        var stage = PublicApprovalViews.StageOf(request, hasSession, input.Now);
        if (stage is not (PublicApprovalStage.Ready or PublicApprovalStage.Answered))
        {
            // A verified customer on a replaced link is told so (410), not asked for the identity check again.
            return await ResultAsync(PublicDecisionOutcome.Unavailable, request, hasSession, input, cancellationToken);
        }

        var answered = stage == PublicApprovalStage.Answered
            || await dbContext.Approvals
                .AnyAsync(a => a.WorkshopId == request.WorkshopId && a.DocumentId == request.DocumentId, cancellationToken);
        if (answered)
        {
            return await ResultAsync(PublicDecisionOutcome.AlreadyAnswered, request, hasSession, input, cancellationToken);
        }

        var built = await BuildApprovalAsync(job, request, input, cancellationToken);
        if (built.IsError)
        {
            return await RefusedAsync(built.FirstError, request, input, cancellationToken);
        }

        var (approval, lines) = built.Value;
        request.Answer(approval.Decision, input.Now);
        var saved = await WorkApprovalStore.SaveAnswerAsync(dbContext, job, approval, lines, null, cancellationToken);
        if (saved.IsError)
        {
            // The transaction cannot be read from after a failed insert, so no page details are loaded.
            return new PublicDecisionResult(
                PublicDecisionOutcome.AlreadyAnswered,
                new PublicApprovalState(PublicApprovalStage.Answered, request.Language));
        }

        var senderEmail = await AlertStaffAsync(job, request, approval, lines, cancellationToken);
        var state = await _views.StateAsync(request, hasSession: true, input.Now, cancellationToken);
        return new PublicDecisionResult(
            PublicDecisionOutcome.Saved,
            state,
            senderEmail,
            new DecisionTiming(approval.At - request.SentAt, approval.Decision));
    }

    private async Task<PublicDecisionResult> ResultAsync(
        PublicDecisionOutcome outcome,
        ApprovalRequest request,
        bool hasSession,
        PublicDecisionInput input,
        CancellationToken cancellationToken) =>
        new(outcome, await _views.StateAsync(request, hasSession, input.Now, cancellationToken));

    /// <summary>
    /// Why an answer from a verified customer could not be built. Only a form that misses an item or the comment is
    /// "invalid" (400, the form again). A version that is no longer the latest reads as replaced (410), and one with
    /// nothing left to ask about, or answered meanwhile, gets the page for that state instead of a misleading form error.
    /// </summary>
    private async Task<PublicDecisionResult> RefusedAsync(
        Error error,
        ApprovalRequest request,
        PublicDecisionInput input,
        CancellationToken cancellationToken)
    {
        if (error.Code == GarageErrors.Approval.AlreadyAnswered.Code)
        {
            return await ResultAsync(PublicDecisionOutcome.AlreadyAnswered, request, true, input, cancellationToken);
        }

        if (error.Code == GarageErrors.Estimate.NotLatest.Code)
        {
            // The page state for a waiting request on an older version is "replaced" (PublicApprovalViews.StateAsync).
            return await ResultAsync(PublicDecisionOutcome.Unavailable, request, true, input, cancellationToken);
        }

        return error.Type == ErrorType.Validation && error.Code != GarageErrors.Estimate.NothingToApprove.Code
            ? await ResultAsync(PublicDecisionOutcome.Invalid, request, true, input, cancellationToken)
            : new PublicDecisionResult(PublicDecisionOutcome.Unavailable, PublicApprovalViews.Neutral);
    }

    private async Task<ErrorOr<(Approval Approval, List<ApprovalLine> Lines)>> BuildApprovalAsync(
        Job job,
        ApprovalRequest request,
        PublicDecisionInput input,
        CancellationToken cancellationToken)
    {
        var target = await WorkApprovalStore.LoadAnswerTargetAsync(dbContext, request.WorkshopId, request.DocumentId, cancellationToken);
        if (target.IsError)
        {
            return target.Errors;
        }

        var decisions = WorkApprovalStore.MatchDecisions(target.Value.Lines, input.Items);
        if (decisions.IsError)
        {
            return decisions.Errors;
        }

        var customerName = await dbContext.Customers
            .Where(c => c.WorkshopId == job.WorkshopId && c.Id == job.CustomerId)
            .Select(c => c.Name)
            .SingleAsync(cancellationToken);
        var created = Approval.Create(
            new ApprovalCreateInput(
                request.WorkshopId,
                job.Id,
                request.DocumentId,
                request.Id,
                customerName,
                ApprovalMethod.OnlineLink,
                input.Comment,
                null,
                null),
            decisions.Value,
            new ApprovalEvidence(
                request.IsSentByMessage ? null : request.RecipientEmail,
                input.ClientAddress,
                input.ClientAgent,
                request.SenderChangedContact ? ApprovalConcern.SenderChangedContact : ApprovalConcern.None),
            input.Now);
        return created.IsError ? created.Errors : created.Value;
    }

    /// <summary>
    /// Tells the sender and the advisers in the app, and returns the email for the sender. The email names no
    /// customer details beyond the comment the customer wrote for the workshop.
    /// </summary>
    private async Task<DecisionEmailContext?> AlertStaffAsync(
        Job job,
        ApprovalRequest request,
        Approval approval,
        List<ApprovalLine> lines,
        CancellationToken cancellationToken)
    {
        var version = await dbContext.DocumentVersions
            .Where(d => d.WorkshopId == request.WorkshopId && d.Id == request.DocumentId)
            .Select(d => d.Version)
            .SingleAsync(cancellationToken);
        var approvedCount = lines.Count(l => l.Decision == ApprovalLineDecision.Approved);
        var details = new StaffAlertDetails(
            approvedCount,
            lines.Count - approvedCount,
            approval.CustomerComment,
            version,
            request.Id,
            approval.Id);
        var recipients = await ApprovalAlerts.AdvisersAndUpAsync(dbContext, request.WorkshopId, cancellationToken);
        recipients.Add(request.SentBy);
        if (job.AssignedMemberId is { } assigned)
        {
            recipients.Add(assigned);
        }

        var lineIds = lines.Select(l => l.JobLineId).ToArray();
        recipients.AddRange(await dbContext.JobLines
            .Where(l => l.WorkshopId == request.WorkshopId && lineIds.Contains(l.Id))
            .Select(l => l.ProposedBy)
            .ToListAsync(cancellationToken));
        var kind = approval.Concern == ApprovalConcern.None ? StaffAlertKind.ApprovalAnswered : StaffAlertKind.AnswerFlagged;
        dbContext.StaffAlerts.AddRange(recipients.Distinct().Select(memberId => StaffAlert.Create(
            request.WorkshopId,
            job.Id,
            memberId,
            kind,
            details,
            approval.At)));
        await dbContext.SaveChangesAsync(cancellationToken);
        return await SenderEmailAsync(job, request, approval, details, cancellationToken);
    }

    private async Task<DecisionEmailContext?> SenderEmailAsync(
        Job job,
        ApprovalRequest request,
        Approval approval,
        StaffAlertDetails details,
        CancellationToken cancellationToken)
    {
        var sender = await (
            from m in dbContext.WorkshopMembers.AsNoTracking()
            join u in dbContext.StaffUsers.AsNoTracking() on m.StaffUserId equals u.Id
            where m.WorkshopId == request.WorkshopId && m.Id == request.SentBy && m.Status == MembershipStatus.Active
            select u.Email)
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(sender))
        {
            return null;
        }

        var workshopName = await dbContext.Workshops
            .Where(w => w.Id == request.WorkshopId)
            .Select(w => w.Name)
            .SingleAsync(cancellationToken);
        return new DecisionEmailContext(
            sender,
            workshopName,
            job.JobNumber,
            details.EstimateVersion ?? 0,
            details.ApprovedCount ?? 0,
            (details.ApprovedCount ?? 0) + (details.DeclinedCount ?? 0),
            approval.CustomerComment ?? string.Empty);
    }
}
