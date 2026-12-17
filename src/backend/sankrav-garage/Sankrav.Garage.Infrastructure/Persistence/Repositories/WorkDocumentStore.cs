using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Idempotency;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Jobs;
using Sankrav.Garage.Domain.Work;
using Sankrav.Garage.Infrastructure.Persistence.JobBook;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

/// <summary>Estimates, completion summaries and delivery. Each freezes a document version in the same transaction.</summary>
internal sealed class WorkDocumentStore(
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts,
    IDocumentPersistence documents)
{
    private readonly WorkJobAccess _access = new(dbContext);

    public async Task<ErrorOr<CreatedWorkDocumentRecord>> CreateEstimateAsync(
        CreateWorkDocumentInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(input.Scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
        var claim = await ClaimAsync(input, RequestKeyScopes.CreateEstimate, cancellationToken);
        if (claim.Outcome != RequestKeyClaimOutcome.Claimed)
        {
            return await AnswerRepeatAsync(input.Scope, claim, tx, cancellationToken);
        }

        var locked = await _access.LockEditableJobAsync(input.Scope, input.JobId, input.ExpectedRevision, cancellationToken);
        if (locked.IsError)
        {
            return locked.Errors;
        }

        var record = await FreezeEstimateAsync(input, locked.Value, claim.ResultId, cancellationToken);
        if (!record.IsError)
        {
            await tx.CommitAsync(cancellationToken);
        }

        return record;
    }

    public async Task<ErrorOr<CreatedWorkDocumentRecord>> CompleteAsync(CompleteJobInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var doc = input.Document;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(doc.Scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
        var claim = await ClaimAsync(doc, RequestKeyScopes.CompleteJob, cancellationToken);
        if (claim.Outcome != RequestKeyClaimOutcome.Claimed)
        {
            return await AnswerRepeatAsync(doc.Scope, claim, tx, cancellationToken);
        }

        var locked = await _access.LockEditableJobAsync(doc.Scope, doc.JobId, doc.ExpectedRevision, cancellationToken);
        if (locked.IsError)
        {
            return locked.Errors;
        }

        var record = await FreezeCompletionAsync(input, locked.Value, claim.ResultId, cancellationToken);
        if (!record.IsError)
        {
            await tx.CommitAsync(cancellationToken);
        }

        return record;
    }

    private async Task<ErrorOr<CreatedWorkDocumentRecord>> AnswerRepeatAsync(
        WorkshopScope scope,
        RequestKeyClaim claim,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken cancellationToken) =>
        claim.Outcome == RequestKeyClaimOutcome.Mismatch
            ? GarageErrors.Job.RequestKeyReused
            : await ReplayAsync(scope, claim.ResultId, tx, cancellationToken);

    private async Task<ErrorOr<CreatedWorkDocumentRecord>> FreezeEstimateAsync(
        CreateWorkDocumentInput input,
        Job job,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        var state = await WorkState.LoadAsync(dbContext, scope.WorkshopId, job.Id, track: false, cancellationToken);
        if (!state.LiveLines.Any(l => l.UnitPricePaise.HasValue))
        {
            return GarageErrors.Estimate.NoPricedLines;
        }

        var (previous, previousLines) = await LoadPreviousEstimateAsync(scope.WorkshopId, job.Id, cancellationToken);
        var built = EstimateBuilder.Build(new EstimateBuildInput(
            await WorkshopSnapshotAsync(scope.WorkshopId, cancellationToken),
            job,
            state.LiveLines.Select(l => new EstimateSourceLine(l, state.Coverage[l.Id])).ToArray(),
            previous?.Version,
            previousLines));

        // Every line the customer will be asked about must say why it is needed and what happens without it
        // (S5-2). Checked when the version is frozen, so no estimate that cannot be sent is ever made.
        if (built.Lines.Any(l => l.NeedsApproval && !JobLine.HasReasons(l.ReasonNeeded, l.ImpactIfNotDone)))
        {
            return GarageErrors.Estimate.ReasonsMissing;
        }

        var version = NewVersion(input, documentId, DocumentKind.Estimate, (previous?.Version ?? 0) + 1, built.Content);
        await SaveEstimateAsync(job, version, built, input, cancellationToken);
        return await RecordAsync(scope, job, version, FrozenDocumentContent.ForEstimate(built.Content), false, cancellationToken);
    }

    private async Task SaveEstimateAsync(
        Job job,
        DocumentVersion version,
        BuiltEstimate built,
        CreateWorkDocumentInput input,
        CancellationToken cancellationToken)
    {
        dbContext.DocumentVersions.Add(version);
        dbContext.EstimateLines.AddRange(built.Lines.Select(l => EstimateLine.Create(version.WorkshopId, version.Id, l)));
        dbContext.JobEvents.Add(JobEvent.Record(
            job,
            JobEventKind.EstimateCreated,
            [new JobFieldChange("estimate", null, $"v{version.Version}")],
            input.Scope.MemberId,
            input.Now));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<(DocumentVersion? Version, List<EstimateLine> Lines)> LoadPreviousEstimateAsync(
        Guid workshopId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var previous = await LatestVersionAsync(workshopId, jobId, DocumentKind.Estimate, cancellationToken);
        if (previous is null)
        {
            return (null, []);
        }

        var lines = await dbContext.EstimateLines
            .AsNoTracking()
            .Where(l => l.WorkshopId == workshopId && l.DocumentId == previous.Id)
            .ToListAsync(cancellationToken);
        return (previous, lines);
    }

    private async Task<ErrorOr<CreatedWorkDocumentRecord>> FreezeCompletionAsync(
        CompleteJobInput input,
        Job job,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var doc = input.Document;
        var scope = doc.Scope;
        var state = await WorkState.LoadAsync(dbContext, scope.WorkshopId, job.Id, track: true, cancellationToken);
        var built = await BuildCompletionAsync(input, job, state, cancellationToken);
        if (built.IsError)
        {
            return built.Errors;
        }

        var content = built.Value;
        var change = job.Complete(doc.ExpectedRevision, content.DifferenceReason, content.ExternalBillNumber, scope.Actor, doc.Now);
        if (change.IsError)
        {
            return change.Errors;
        }

        var previous = await LatestVersionAsync(scope.WorkshopId, job.Id, DocumentKind.Completion, cancellationToken);
        var version = NewVersion(doc, documentId, DocumentKind.Completion, (previous?.Version ?? 0) + 1, content);
        dbContext.DocumentVersions.Add(version);
        state.ApplyTo(job);
        if (change.Value.Event is { } jobEvent)
        {
            dbContext.JobEvents.Add(jobEvent);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await RecordAsync(scope, job, version, FrozenDocumentContent.ForCompletion(content), false, cancellationToken);
    }

    private async Task<ErrorOr<CompletionContentV1>> BuildCompletionAsync(
        CompleteJobInput input,
        Job job,
        WorkState state,
        CancellationToken cancellationToken)
    {
        var snapshot = await WorkshopSnapshotAsync(input.Document.Scope.WorkshopId, cancellationToken);
        return CompletionBuilder.Build(
            new CompletionBuildInput(
                snapshot,
                job,
                state.AllLines.Select(l => new CompletionSourceLine(l, state.CoverageLineFor(l))).ToArray(),
                input.Details.DifferenceReason,

                // Completing again without a bill number keeps the one already on the job, so the frozen summary
                // and the job never disagree.
                string.IsNullOrWhiteSpace(input.Details.ExternalBillNumber)
                    ? job.ExternalBillNumber
                    : input.Details.ExternalBillNumber,
                input.Document.Now),
            out _);
    }

    public async Task<ErrorOr<DeliveredJobRecord>> DeliverAsync(DeliverJobInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope;
        await using var tx = await dbContext.BeginWorkshopTransactionAsync(scope.WorkshopId, cancellationToken);
        await lockTimeouts.SetLockTimeoutAsync(dbContext, LockWait.Standard, cancellationToken);
        var locked = await _access.LockEditableJobAsync(scope, input.JobId, input.ExpectedRevision, cancellationToken);
        if (locked.IsError)
        {
            return locked.Errors;
        }

        var job = locked.Value;
        var bill = string.IsNullOrWhiteSpace(input.ExternalBillNumber) ? null : input.ExternalBillNumber.Trim();
        var change = job.Deliver(input.ExpectedRevision, bill, scope.Actor, input.Now);
        if (change.IsError)
        {
            return change.Errors;
        }

        if (change.Value.Event is { } jobEvent)
        {
            dbContext.JobEvents.Add(jobEvent);
        }

        var newCompletion = await ReissueCompletionForBillAsync(scope, job, bill, input.Now, cancellationToken);
        await WorkApprovalStore.CancelWaitingRequestsAsync(dbContext, job, scope.MemberId, input.Now, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Stage 4 rule, in the same transaction: delivery shortens every live share link for this job.
        await documents.ShortenLinksOnJobDeliveredAsync(scope.WorkshopId, job.Id, input.Now, cancellationToken);
        var work = await _access.BuildWorkAsync(scope, job, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new DeliveredJobRecord(
            work,
            newCompletion is null ? null : newCompletion with { Work = work });
    }

    private async Task<CreatedWorkDocumentRecord?> ReissueCompletionForBillAsync(
        WorkshopScope scope,
        Job job,
        string? bill,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var latest = await LatestVersionAsync(scope.WorkshopId, job.Id, DocumentKind.Completion, cancellationToken);
        if (bill is null || latest is null)
        {
            return null;
        }

        var content = DocumentVersionStore.DeserializeContent(latest).Completion!;
        if (string.Equals(content.ExternalBillNumber, bill, StringComparison.Ordinal))
        {
            return null;
        }

        var updated = content with { ExternalBillNumber = bill };
        var input = new CreateWorkDocumentInput(scope, job.Id, job.Revision, Guid.Empty, string.Empty, latest.Language, now);
        var version = NewVersion(input, Guid.NewGuid(), DocumentKind.Completion, latest.Version + 1, updated);
        dbContext.DocumentVersions.Add(version);
        var names = await _access.Builder.LoadMemberNamesAsync(scope.WorkshopId, cancellationToken);
        var name = names.GetValueOrDefault(scope.MemberId, string.Empty);
        return new CreatedWorkDocumentRecord(version, FrozenDocumentContent.ForCompletion(updated), name, false, null!);
    }

    private Task<RequestKeyClaim> ClaimAsync(CreateWorkDocumentInput input, string keyScope, CancellationToken cancellationToken) =>
        RequestKeyLedger.ClaimAsync(
            dbContext,
            new RequestKeyClaimInput(
                input.Scope.WorkshopId,
                keyScope,
                input.RequestKey,
                input.RequestFingerprint,
                Guid.NewGuid(),
                input.Now),
            cancellationToken);

    private async Task<ErrorOr<CreatedWorkDocumentRecord>> ReplayAsync(
        WorkshopScope scope,
        Guid documentId,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken cancellationToken)
    {
        var version = await dbContext.DocumentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(d => d.WorkshopId == scope.WorkshopId && d.Id == documentId, cancellationToken);
        var job = version is null
            ? null
            : await dbContext.Jobs.AsNoTracking().SingleOrDefaultAsync(
                j => j.WorkshopId == scope.WorkshopId && j.Id == version.JobId,
                cancellationToken);
        if (version is null || job is null || !JobQueries.CanSee(scope, job))
        {
            return GarageErrors.Document.NotFound;
        }

        var content = DocumentVersionStore.DeserializeContent(version);
        var record = await RecordAsync(scope, job, version, content, true, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return record;
    }

    private async Task<CreatedWorkDocumentRecord> RecordAsync(
        WorkshopScope scope,
        Job job,
        DocumentVersion version,
        FrozenDocumentContent content,
        bool replayed,
        CancellationToken cancellationToken)
    {
        var names = await _access.Builder.LoadMemberNamesAsync(scope.WorkshopId, cancellationToken);
        var work = await _access.BuildWorkAsync(scope, job, cancellationToken);
        var creator = names.GetValueOrDefault(version.CreatedBy, string.Empty);
        return new CreatedWorkDocumentRecord(version, content, creator, replayed, work);
    }

    private Task<DocumentVersion?> LatestVersionAsync(
        Guid workshopId,
        Guid jobId,
        DocumentKind kind,
        CancellationToken cancellationToken) =>
        dbContext.DocumentVersions
            .AsNoTracking()
            .Where(d => d.WorkshopId == workshopId && d.JobId == jobId && d.Kind == kind)
            .OrderByDescending(d => d.Version)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<WorkshopReceiptSnapshot> WorkshopSnapshotAsync(Guid workshopId, CancellationToken cancellationToken)
    {
        var workshop = await dbContext.Workshops.AsNoTracking().SingleAsync(w => w.Id == workshopId, cancellationToken);
        return new WorkshopReceiptSnapshot(workshop.Name, workshop.Phone, workshop.Address, workshop.TimeZone);
    }

    private static DocumentVersion NewVersion<T>(CreateWorkDocumentInput input, Guid id, DocumentKind kind, int number, T content)
    {
        var json = JsonSerializer.Serialize(content, DocumentVersionStore.ContentJsonOptions);
        return DocumentVersion.Create(new DocumentVersionCreateInput(
            id,
            input.Scope.WorkshopId,
            input.JobId,
            kind,
            number,
            1,
            json,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
            input.Language,
            input.Scope.MemberId,
            input.Now));
    }
}
