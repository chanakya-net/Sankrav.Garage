using ErrorOr;
using FluentValidation;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Approvals.Messages;
using Sankrav.Garage.Application.Features.Work;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Approvals.Handlers;

public sealed record SendApprovalRequestCommand(Guid DocumentId);

public sealed record ResendApprovalRequestCommand(Guid RequestId);

public sealed record CancelApprovalRequestCommand(Guid RequestId);

/// <summary>
/// Sends, resends and cancels approval requests. The link is built here from the raw token and goes only into the
/// WhatsApp message or the email; no staff response ever carries it.
/// </summary>
public sealed class ApprovalRequestCommandHandler(
    IApprovalPersistence persistence,
    IJobWorkPersistence work,
    IOpaqueTokenPrimitives tokenPrimitives,
    IApprovalIdentityPrimitives identity,
    IMessageBus bus,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    private const int LinkTokenBytes = 32;

    /// <summary>Messages to customers are always in English, whatever the language of the estimate.</summary>
    private const string MessageLanguage = "en-IN";

    public async Task<ErrorOr<JobWorkDto>> Handle(SendApprovalRequestCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var allowed = await EnsureSeesPricesAsync(scope.Value, cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        var token = tokenPrimitives.CreateToken(LinkTokenBytes);
        var sent = await persistence.SendAsync(
            new SendApprovalInput(scope.Value, command.DocumentId, token.Hash, identity.HashIdentity, timeProvider.GetUtcNow()),
            cancellationToken);
        return sent.IsError ? sent.Errors : await QueueAsync(sent.Value, token);
    }

    public async Task<ErrorOr<JobWorkDto>> Handle(ResendApprovalRequestCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var allowed = await EnsureSeesPricesAsync(scope.Value, cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        var token = tokenPrimitives.CreateToken(LinkTokenBytes);
        var sent = await persistence.ResendAsync(
            new ResendApprovalInput(scope.Value, command.RequestId, token.Hash, identity.HashIdentity, timeProvider.GetUtcNow()),
            cancellationToken);
        return sent.IsError ? sent.Errors : await QueueAsync(sent.Value, token);
    }

    public async Task<ErrorOr<JobWorkDto>> Handle(CancelApprovalRequestCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.CancelAsync(scope.Value, command.RequestId, timeProvider.GetUtcNow(), cancellationToken);
    }

    /// <summary>A mechanic who cannot see prices cannot send priced work to the customer either (WorkPriceAccess).</summary>
    private Task<ErrorOr<Success>> EnsureSeesPricesAsync(WorkshopScope scope, CancellationToken cancellationToken) =>
        WorkPriceAccess.EnsureSeesPricesAsync(work, scope, cancellationToken);

    /// <summary>By WhatsApp when the customer can get it there, with the email as the fallback. Otherwise by email.</summary>
    private async Task<ErrorOr<JobWorkDto>> QueueAsync(SentApprovalRecord record, OpaqueToken token)
    {
        if (record.Email is not { } context)
        {
            return record.Work;
        }

        var email = context.RecipientEmail is null
            ? null
            : new ApprovalRequestEmailMessage(
                context.RecipientEmail,
                context.WorkshopName,
                context.VehicleRegistration,
                context.EstimatedTotalPaise,
                identity.BuildApprovalUrl(token.Plaintext),
                context.LinkEndsAt,
                context.TimeZone,
                MessageLanguage);
        if (record.WhatsApp is { } target)
        {
            await bus.PublishAsync(new DispatchApprovalWhatsAppMessage(
                context.WorkshopId,
                context.RequestId,
                token.Hash,
                ApprovalMessageComposer.Consent(target),
                ApprovalMessageComposer.Message(target, token.Plaintext, timeProvider.GetUtcNow()))
            {
                Fallback = email,
            });
        }
        else
        {
            await bus.PublishAsync(new DispatchApprovalRequestEmailMessage(
                context.WorkshopId, context.RequestId, token.Hash, email!));
        }

        return record.Work;
    }
}

public sealed record StaffItemDecision(Guid JobLineId, ApprovalLineDecision Decision, string? Note);

public sealed record RecordStaffApprovalCommand(
    Guid DocumentId,
    string ApprovedByName,
    ApprovalMethod Method,
    string? EvidenceNote,
    IReadOnlyList<StaffItemDecision> Items);

public sealed class RecordStaffApprovalCommandValidator : AbstractValidator<RecordStaffApprovalCommand>
{
    public RecordStaffApprovalCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.ApprovedByName).NotEmpty().MaximumLength(Approval.NameMaxLength);
        RuleFor(x => x.Method).IsInEnum().NotEqual(ApprovalMethod.OnlineLink);
        RuleFor(x => x.EvidenceNote).MaximumLength(Approval.EvidenceNoteMaxLength);
        RuleFor(x => x.Items).NotEmpty().Must(i => i.Count <= 200);
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.JobLineId).NotEmpty();
            item.RuleFor(i => i.Decision).IsInEnum();
            item.RuleFor(i => i.Note).MaximumLength(Approval.NoteMaxLength);
        });
    }
}

/// <summary>Records an answer the customer gave by phone, in person or by message. Online answers come only from the page.</summary>
public sealed class RecordStaffApprovalCommandHandler(
    IJobWorkPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<JobWorkDto>> Handle(RecordStaffApprovalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        if (scope.IsError)
        {
            return scope.Errors;
        }

        var items = command.Items.Select(i => new ItemDecisionInput(i.JobLineId, i.Decision, i.Note)).ToArray();
        var recorded = await persistence.RecordStaffApprovalAsync(
            new RecordStaffApprovalInput(
                scope.Value,
                command.DocumentId,
                command.ApprovedByName,
                command.Method,
                command.EvidenceNote,
                items,
                timeProvider.GetUtcNow()),
            cancellationToken);
        if (!recorded.IsError)
        {
            RecordTimeToAnswer(recorded.Value, command.DocumentId);
        }

        return recorded;
    }

    /// <summary>
    /// An answer staff record against a request still open for this version settles that request (it is then the
    /// only answered request of the version), so its time to answer counts like an online one, under its own method.
    /// </summary>
    internal static void RecordTimeToAnswer(JobWorkDto work, Guid documentId)
    {
        ArgumentNullException.ThrowIfNull(work);
        var approval = work.Approvals.FirstOrDefault(a => a.DocumentId == documentId);
        var request = work.Requests.FirstOrDefault(r => r.DocumentId == documentId
            && r.Status is ApprovalRequestStatus.Approved or ApprovalRequestStatus.Declined or ApprovalRequestStatus.PartlyApproved);
        if (approval is not null && request is not null)
        {
            ApprovalMetrics.RecordTimeToAnswer(approval.At - request.SentAt, approval.Method, approval.Decision);
        }
    }
}

public sealed record ListStaffAlertsQuery;

public sealed record MarkStaffAlertsReadCommand(Guid? AlertId);

public sealed class StaffAlertHandler(
    IApprovalPersistence persistence,
    ICurrentStaffContext currentStaff,
    TimeProvider timeProvider)
{
    public async Task<ErrorOr<StaffAlertsDto>> Handle(ListStaffAlertsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError ? scope.Errors : await persistence.ListAlertsAsync(scope.Value, cancellationToken);
    }

    public async Task<ErrorOr<Success>> Handle(MarkStaffAlertsReadCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var scope = currentStaff.ResolveWorkshopScope();
        return scope.IsError
            ? scope.Errors
            : await persistence.MarkAlertReadAsync(scope.Value, command.AlertId, timeProvider.GetUtcNow(), cancellationToken);
    }
}
