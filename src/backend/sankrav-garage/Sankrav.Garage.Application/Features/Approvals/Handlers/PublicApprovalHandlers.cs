using Microsoft.Extensions.Logging;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Approvals.Messages;
using Sankrav.Garage.Application.Features.Documents.Handlers;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Application.Features.Approvals.Handlers;

/// <summary>Who is asking for the page. A browser that is signed in as staff is never shown a customer's approval.</summary>
public sealed record PublicApprovalCaller(string Token, string? SessionToken, bool StaffBrowser)
{
    public override string ToString() => nameof(PublicApprovalCaller);
}

public sealed record GetPublicApprovalPageQuery(PublicApprovalCaller Caller)
{
    public override string ToString() => nameof(GetPublicApprovalPageQuery);
}

public sealed record VerifyApprovalIdentityCommand(PublicApprovalCaller Caller, string JobNumber, string PhoneDigits)
{
    public override string ToString() => nameof(VerifyApprovalIdentityCommand);
}

public sealed record PublicItemChoice(Guid LineId, string? Decision, string? Note);

public sealed record ReviewApprovalDecisionCommand(
    PublicApprovalCaller Caller,
    IReadOnlyList<PublicItemChoice> Items,
    string? Comment,
    bool Edit = false)
{
    public override string ToString() => nameof(ReviewApprovalDecisionCommand);
}

public sealed record SubmitApprovalDecisionCommand(
    PublicApprovalCaller Caller,
    IReadOnlyList<PublicItemChoice> Items,
    string? Comment,
    string? ClientAddress,
    string? ClientAgent)
{
    public override string ToString() => nameof(SubmitApprovalDecisionCommand);
}

/// <summary>
/// The customer's approval page: identity check, decide, confirm, save. Every answer is one HTML page with no script.
/// </summary>
public sealed partial class PublicApprovalHandler(
    IApprovalPersistence persistence,
    IOpaqueTokenPrimitives tokenPrimitives,
    IApprovalIdentityPrimitives identity,
    IApprovalPageRenderer renderer,
    IMessageBus bus,
    TimeProvider timeProvider,
    ILogger<PublicApprovalHandler> logger)
{
    private const int SessionTokenBytes = 32;

    public async Task<PublicHtmlResponse> Handle(GetPublicApprovalPageQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var caller = query.Caller;
        var token = GetPublicDocumentPageQueryHandler.NormalizeToken(caller.Token);
        if (caller.StaffBrowser)
        {
            return StaffBrowser(token);
        }

        var state = await persistence.InspectAsync(
            tokenPrimitives.HashToken(token),
            HashSession(caller.SessionToken),
            timeProvider.GetUtcNow(),
            cancellationToken);
        return Page(token, state, ApprovalPageKind.Decide, hadSession: caller.SessionToken is not null);
    }

    public async Task<PublicHtmlResponse> Handle(VerifyApprovalIdentityCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var token = GetPublicDocumentPageQueryHandler.NormalizeToken(command.Caller.Token);
        if (command.Caller.StaffBrowser)
        {
            return StaffBrowser(token);
        }

        var jobNumber = ApprovalIdentityText.NormalizeJobNumber(command.JobNumber);
        var digits = ApprovalIdentityText.LastPhoneDigits(command.PhoneDigits);
        var result = await persistence.VerifyAsync(
            new PublicVerifyInput(
                tokenPrimitives.HashToken(token),
                (requestId, stored) => identity.VerifyIdentity(requestId, stored, jobNumber, digits),
                tokenPrimitives.CreateToken(SessionTokenBytes),
                timeProvider.GetUtcNow()),
            cancellationToken);

        if (result.WrongDetails && result.State.Stage != PublicApprovalStage.Locked)
        {
            var html = renderer.Render(new ApprovalPageModel(
                ApprovalPageKind.Identity,
                token,
                result.State.Language,
                result.State.WorkshopName,
                ErrorKey: "wrong"));
            return new PublicHtmlResponse(401, html);
        }

        var page = Page(token, result.State, ApprovalPageKind.Decide, hadSession: false);
        return result.SessionTokenPlaintext is null
            ? page
            : page with { NewSessionToken = result.SessionTokenPlaintext, NewSessionExpiresAt = result.SessionExpiresAt };
    }

    public async Task<PublicHtmlResponse> Handle(ReviewApprovalDecisionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var token = GetPublicDocumentPageQueryHandler.NormalizeToken(command.Caller.Token);
        if (command.Caller.StaffBrowser)
        {
            return StaffBrowser(token);
        }

        var state = await persistence.InspectAsync(
            tokenPrimitives.HashToken(token),
            HashSession(command.Caller.SessionToken),
            timeProvider.GetUtcNow(),
            cancellationToken);
        var hadSession = command.Caller.SessionToken is not null;
        if (state.Stage != PublicApprovalStage.Ready || state.View is null)
        {
            return Page(token, state, ApprovalPageKind.Decide, hadSession);
        }

        var draft = ParseChoices(command.Items, state.View, out var complete);
        var comment = command.Comment?.Trim();
        var errorKey = command.Edit ? null : !complete ? "incomplete" : !IsValidComment(comment) ? "comment" : null;
        var kind = errorKey is null && !command.Edit ? ApprovalPageKind.Confirm : ApprovalPageKind.Decide;
        var html = renderer.Render(
            new ApprovalPageModel(kind, token, state.Language, state.WorkshopName, state.View, draft, comment, errorKey));
        return new PublicHtmlResponse(errorKey is null ? 200 : 400, html);
    }

    public async Task<PublicHtmlResponse> Handle(SubmitApprovalDecisionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var token = GetPublicDocumentPageQueryHandler.NormalizeToken(command.Caller.Token);
        if (command.Caller.StaffBrowser)
        {
            return StaffBrowser(token);
        }

        var hadSession = command.Caller.SessionToken is not null;
        var items = command.Items
            .Select(i => new ItemDecisionInput(i.LineId, ParseDecision(i.Decision) ?? 0, NormalizeNote(i.Note)))
            .ToArray();
        var result = await persistence.DecideAsync(
            new PublicDecisionInput(
                tokenPrimitives.HashToken(token),
                HashSession(command.Caller.SessionToken),
                items,
                command.Comment?.Trim(),
                command.ClientAddress,
                Truncate(command.ClientAgent, Approval.ClientAgentMaxLength),
                timeProvider.GetUtcNow()),
            cancellationToken);

        if (result.Timing is { } timing)
        {
            ApprovalMetrics.RecordTimeToAnswer(timing.TimeToAnswer, ApprovalMethod.OnlineLink, timing.Decision);
            var minutes = timing.TimeToAnswer.TotalMinutes;
            LogAnswered(logger, minutes, timing.Decision);
        }

        if (result.SenderEmail is { } sender)
        {
            await bus.PublishAsync(new DispatchApprovalDecisionEmailMessage(new ApprovalDecisionEmailMessage(
                sender.RecipientEmail,
                sender.WorkshopName,
                sender.JobNumber,
                sender.EstimateVersion,
                sender.ApprovedCount,
                sender.ItemCount,
                sender.CustomerComment)));
        }

        return result.Outcome switch
        {
            PublicDecisionOutcome.Invalid => InvalidDecision(token, result.State, command, hadSession),
            PublicDecisionOutcome.AlreadyAnswered => Page(token, result.State, ApprovalPageKind.Decide, hadSession) with
            {
                StatusCode = 409,
            },
            PublicDecisionOutcome.SessionRequired => Page(token, result.State, ApprovalPageKind.Decide, hadSession) with
            {
                StatusCode = 401,
            },
            _ => Page(token, result.State, ApprovalPageKind.Decide, hadSession),
        };
    }

    /// <summary>The decide step again, saying what is wrong: an item left unanswered first, then the comment.</summary>
    private PublicHtmlResponse InvalidDecision(
        string token,
        PublicApprovalState state,
        SubmitApprovalDecisionCommand command,
        bool hadSession)
    {
        if (state.View is not { } view)
        {
            return Page(token, state, ApprovalPageKind.Decide, hadSession) with { StatusCode = 400 };
        }

        var draft = ParseChoices(command.Items, view, out var complete);
        var comment = command.Comment?.Trim();
        var errorKey = !complete || IsValidComment(comment) ? "incomplete" : "comment";
        var html = renderer.Render(new ApprovalPageModel(
            ApprovalPageKind.Decide,
            token,
            state.Language,
            state.WorkshopName,
            view,
            draft,
            comment,
            errorKey));
        return new PublicHtmlResponse(400, html);
    }

    private PublicHtmlResponse Page(string token, PublicApprovalState state, ApprovalPageKind readyKind, bool hadSession)
    {
        var (status, kind) = state.Stage switch
        {
            PublicApprovalStage.Ready => (200, readyKind),
            PublicApprovalStage.NeedsIdentity => (200, ApprovalPageKind.Identity),
            PublicApprovalStage.Answered => (200, ApprovalPageKind.Answered),
            PublicApprovalStage.Locked => (423, ApprovalPageKind.Locked),
            PublicApprovalStage.Replaced => (410, ApprovalPageKind.Replaced),
            _ => (404, ApprovalPageKind.Unavailable),
        };

        // The neutral page never carries the workshop's name or the request's language.
        var neutral = kind == ApprovalPageKind.Unavailable;
        var view = kind is ApprovalPageKind.Decide or ApprovalPageKind.Confirm or ApprovalPageKind.Answered ? state.View : null;
        var html = renderer.Render(new ApprovalPageModel(
            kind,
            token,
            neutral ? DocumentLanguages.Default : state.Language,
            neutral ? null : state.WorkshopName,
            view));
        // An answered page keeps the session, so a refresh still shows the customer their answers. A paused link
        // (work complete) keeps it too, so the customer can carry on if the job is reopened.
        var clear = hadSession
            && state.Stage is not (PublicApprovalStage.Ready or PublicApprovalStage.Answered or PublicApprovalStage.Paused);
        return new PublicHtmlResponse(status, html, ClearSessionCookie: clear);
    }

    private PublicHtmlResponse StaffBrowser(string token) =>
        new(403, renderer.Render(new ApprovalPageModel(ApprovalPageKind.StaffBrowser, token, DocumentLanguages.Default)));

    private string? HashSession(string? sessionToken) =>
        string.IsNullOrWhiteSpace(sessionToken) || sessionToken.Length > 128
            ? null
            : tokenPrimitives.HashToken(sessionToken.Trim());

    private static List<ItemDecisionInput> ParseChoices(
        IReadOnlyList<PublicItemChoice> choices,
        PublicApprovalView view,
        out bool complete)
    {
        var byLine = choices
            .GroupBy(c => c.LineId)
            .ToDictionary(g => g.Key, g => g.Last());
        var draft = new List<ItemDecisionInput>(view.Items.Count);
        complete = true;
        foreach (var item in view.Items)
        {
            var decision = byLine.TryGetValue(item.LineId, out var choice) ? ParseDecision(choice.Decision) : null;
            if (decision is null)
            {
                complete = false;
                continue;
            }

            draft.Add(new ItemDecisionInput(item.LineId, decision.Value, NormalizeNote(choice!.Note)));
        }

        return draft;
    }

    private static ApprovalLineDecision? ParseDecision(string? raw) => raw switch
    {
        ApprovalFormFields.Approve => ApprovalLineDecision.Approved,
        ApprovalFormFields.Decline => ApprovalLineDecision.Declined,
        _ => null,
    };

    private static string? NormalizeNote(string? note)
    {
        var trimmed = note?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : Truncate(trimmed, Approval.NoteMaxLength);
    }

    private static bool IsValidComment(string? comment) =>
        comment is { Length: >= Approval.CommentMinLength and <= Approval.CommentMaxLength };

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];

    // Only the elapsed time and the decision: no token, job, customer or comment.
    [LoggerMessage(Level = LogLevel.Information, Message = "Approval answered online after {ElapsedMinutes} minutes: {Decision}.")]
    private static partial void LogAnswered(ILogger logger, double elapsedMinutes, ApprovalDecision decision);
}
