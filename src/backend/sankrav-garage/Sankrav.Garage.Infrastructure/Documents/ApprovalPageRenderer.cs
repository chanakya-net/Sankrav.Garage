using System.Globalization;
using System.Text;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Application.Features.Approvals;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Work.Abstractions;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>
/// The customer's approval page as plain HTML forms. No script runs; each step posts to the server. Every value is
/// HTML-encoded, and the token appears only in form actions on the page it already came from.
/// </summary>
public sealed class ApprovalPageRenderer : IApprovalPageRenderer
{
    public string Render(ApprovalPageModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var s = WorkLocalizer.For(model.Language);
        var sb = new StringBuilder("<main class=\"wrap\">");
        var title = model.Kind switch
        {
            ApprovalPageKind.Identity => AppendIdentity(sb, s, model),
            ApprovalPageKind.Decide when model.View is { } view => AppendDecide(sb, s, model, view),
            ApprovalPageKind.Confirm when model.View is { } view => AppendConfirm(sb, s, model, view),
            ApprovalPageKind.Answered => AppendAnswered(sb, s, model),
            ApprovalPageKind.Locked => AppendMessage(sb, s.LockedTitle, s.LockedBody, model.WorkshopName),
            ApprovalPageKind.Replaced => AppendMessage(sb, s.ReplacedTitle, s.ReplacedBody, model.WorkshopName),
            ApprovalPageKind.StaffBrowser => AppendMessage(sb, s.StaffBrowserTitle, s.StaffBrowserBody, null),
            _ => AppendMessage(sb, s.UnavailableTitle, s.UnavailableBody, model.WorkshopName),
        };
        sb.Append("</main>");
        return PublicDocumentHtmlRenderer.WrapPage(s.Language, title, sb.ToString());
    }

    private static string AppendIdentity(StringBuilder sb, WorkStrings s, ApprovalPageModel model)
    {
        sb.Append("<section class=\"card\">");
        AppendHeading(sb, s.PageTitle, model.WorkshopName);
        sb.Append(CultureInfo.InvariantCulture, $"<p>{Enc(s.IdentityIntro)}</p>");
        if (model.ErrorKey is not null)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"error\" role=\"alert\">{Enc(s.WrongIdentity)}</div>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<form method=\"post\" action=\"{Enc(Action(model.Token, "verify"))}\">");
        AppendInput(sb, ApprovalFormFields.JobNumber, s.JobNumberInputLabel, "text", 20);
        AppendInput(sb, ApprovalFormFields.PhoneDigits, s.PhoneDigitsLabel, "tel", 6);
        sb.Append(CultureInfo.InvariantCulture, $"<button class=\"btn\" type=\"submit\">{Enc(s.ContinueButton)}</button></form>");
        sb.Append("</section>");
        return s.PageTitle;
    }

    private static string AppendDecide(StringBuilder sb, WorkStrings s, ApprovalPageModel model, PublicApprovalView view)
    {
        AppendNotInvoice(sb, s, model.Language);
        AppendSummary(sb, s, view);
        var draft = (model.Draft ?? []).ToDictionary(d => d.JobLineId);
        if (model.ErrorKey is { } error)
        {
            var text = error == "comment" ? s.CommentError : s.IncompleteError;
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"error\" role=\"alert\">{Enc(text)}</div>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<form method=\"post\" action=\"{Enc(Action(model.Token, "review"))}\">");
        foreach (var item in view.Items)
        {
            AppendDecisionItem(sb, s, item, draft.GetValueOrDefault(item.LineId));
        }

        AppendApprovedEarlier(sb, s, view);
        AppendRoughTotal(sb, s, view);
        sb.Append("<section class=\"card\">");
        sb.Append(CultureInfo.InvariantCulture, $"<label for=\"c\"><strong>{Enc(s.CommentLabel)}</strong></label>");
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">{Enc(s.CommentHint)}</p>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<textarea id=\"c\" name=\"{ApprovalFormFields.Comment}\" rows=\"3\" maxlength=\"500\" required>");
        sb.Append(Enc(model.Comment ?? string.Empty)).Append("</textarea></section>");
        sb.Append(CultureInfo.InvariantCulture, $"<button class=\"btn\" type=\"submit\">{Enc(s.ReviewButton)}</button></form>");
        AppendCallGarage(sb, s, view);
        return s.PageTitle;
    }

    private static void AppendDecisionItem(StringBuilder sb, WorkStrings s, PublicApprovalItem item, ItemDecisionInput? chosen)
    {
        var id = item.LineId.ToString("N");
        sb.Append("<section class=\"card\"><fieldset style=\"border:0;padding:0;margin:0\">");
        sb.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" name=\"{ApprovalFormFields.Item}\" value=\"{id}\" />");
        sb.Append("<legend style=\"width:100%\">");
        PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
        sb.Append("</legend>");
        PublicWorkHtml.AppendReasons(sb, s, item.ReasonNeeded, item.ImpactIfNotDone);
        var name = ApprovalFormFields.DecisionPrefix + id;
        AppendRadio(sb, name, ApprovalFormFields.Approve, s.ApproveOption, chosen?.Decision == ApprovalLineDecision.Approved);
        AppendRadio(sb, name, ApprovalFormFields.Decline, s.DeclineOption, chosen?.Decision == ApprovalLineDecision.Declined);
        sb.Append(CultureInfo.InvariantCulture, $"<label class=\"muted\" for=\"n{id}\">{Enc(s.NoteLabel)}</label>");
        var note = Enc(chosen?.Note ?? string.Empty);
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<input id=\"n{id}\" name=\"{ApprovalFormFields.NotePrefix}{id}\" maxlength=\"200\" value=\"{note}\" />");
        sb.Append("</fieldset></section>");
    }

    private static string AppendConfirm(StringBuilder sb, WorkStrings s, ApprovalPageModel model, PublicApprovalView view)
    {
        var draft = (model.Draft ?? []).ToDictionary(d => d.JobLineId);
        AppendNotInvoice(sb, s, model.Language);
        sb.Append("<section class=\"card\">");
        AppendHeading(sb, s.ConfirmTitle, view.WorkshopName);
        sb.Append("</section>");
        var approved = view.Items.Where(i => draft.GetValueOrDefault(i.LineId)?.Decision == ApprovalLineDecision.Approved).ToList();
        var declined = view.Items.Where(i => draft.GetValueOrDefault(i.LineId)?.Decision == ApprovalLineDecision.Declined).ToList();
        AppendChosen(sb, s, s.StatusApproved, approved, draft, withImpact: false);
        if (declined.Count > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p><strong>{Enc(s.DeclinedConsequence)}</strong></p>");
            AppendChosen(sb, s, s.StatusDeclined, declined, draft, withImpact: true);
        }

        PublicWorkHtml.AppendTotals(sb, [(s.ApprovedTotalLabel, view.ApprovedBeforePaise + approved.Sum(i => i.TotalPaise))]);
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">{Enc(s.FinalAmountPromise)}</p>");
        sb.Append("<section class=\"card\">");
        PublicDocumentHtmlRenderer.AppendKv(sb, s.CommentLabel, model.Comment ?? string.Empty);
        sb.Append("</section>");
        sb.Append(CultureInfo.InvariantCulture, $"<form method=\"post\" action=\"{Enc(Action(model.Token, "decision"))}\">");
        AppendHiddenDraft(sb, view, draft, model.Comment);
        sb.Append(CultureInfo.InvariantCulture, $"<button class=\"btn\" type=\"submit\">{Enc(s.SubmitButton)}</button>");
        var editAction = Enc(Action(model.Token, "review"));
        sb.Append(
            CultureInfo.InvariantCulture,
            $" <button class=\"btn\" type=\"submit\" name=\"{ApprovalFormFields.Edit}\" value=\"1\" formaction=\"{editAction}\">");
        sb.Append(Enc(s.ChangeButton)).Append("</button></form>");
        return s.ConfirmTitle;
    }

    private static void AppendChosen(
        StringBuilder sb,
        WorkStrings s,
        string heading,
        List<PublicApprovalItem> items,
        Dictionary<Guid, ItemDecisionInput> draft,
        bool withImpact)
    {
        if (items.Count == 0)
        {
            return;
        }

        sb.Append(CultureInfo.InvariantCulture, $"<section class=\"card\"><h2>{Enc(heading)}</h2>");
        foreach (var item in items)
        {
            PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
            PublicWorkHtml.AppendReasons(sb, s, null, withImpact ? item.ImpactIfNotDone : null);
            if (draft.GetValueOrDefault(item.LineId)?.Note is { } note)
            {
                PublicDocumentHtmlRenderer.AppendKv(sb, s.NoteLabel, note);
            }
        }

        sb.Append("</section>");
    }

    private static void AppendHiddenDraft(
        StringBuilder sb,
        PublicApprovalView view,
        Dictionary<Guid, ItemDecisionInput> draft,
        string? comment)
    {
        foreach (var item in view.Items)
        {
            var id = item.LineId.ToString("N");
            var chosen = draft.GetValueOrDefault(item.LineId);
            var value = chosen?.Decision == ApprovalLineDecision.Approved ? ApprovalFormFields.Approve : ApprovalFormFields.Decline;
            Hidden(sb, ApprovalFormFields.Item, id);
            Hidden(sb, ApprovalFormFields.DecisionPrefix + id, chosen is null ? string.Empty : value);
            Hidden(sb, ApprovalFormFields.NotePrefix + id, chosen?.Note ?? string.Empty);
        }

        Hidden(sb, ApprovalFormFields.Comment, comment ?? string.Empty);
    }

    private static string AppendAnswered(StringBuilder sb, WorkStrings s, ApprovalPageModel model)
    {
        sb.Append("<section class=\"card\">");
        AppendHeading(sb, s.AnsweredTitle, model.WorkshopName);
        sb.Append(CultureInfo.InvariantCulture, $"<p>{Enc(s.AnsweredBody)}</p></section>");
        if (model.View is { } view)
        {
            AppendSummary(sb, s, view);
            foreach (var item in view.Items)
            {
                sb.Append("<section class=\"card\">");
                PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
                var status = item.Decision == ApprovalLineDecision.Approved ? s.StatusApproved : s.StatusDeclined;
                sb.Append(CultureInfo.InvariantCulture, $"<p><strong>{Enc(status)}</strong></p></section>");
            }

            AppendCallGarage(sb, s, view);
        }

        return s.AnsweredTitle;
    }

    private static string AppendMessage(StringBuilder sb, string title, string body, string? workshopName)
    {
        sb.Append("<section class=\"card\">");
        AppendHeading(sb, title, workshopName);
        sb.Append(CultureInfo.InvariantCulture, $"<p>{Enc(body)}</p></section>");
        return title;
    }

    private static void AppendSummary(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        var date = DocumentLocalizer.FormatWorkshopDateTime(view.EstimateDate, view.TimeZone);
        sb.Append("<section class=\"card\">");
        AppendHeading(sb, $"{s.EstimateTitle} v{view.EstimateVersion.ToString(CultureInfo.InvariantCulture)}", view.WorkshopName);
        PublicDocumentHtmlRenderer.AppendKv(sb, s.JobNumberInputLabel, view.JobNumber);
        PublicDocumentHtmlRenderer.AppendKv(sb, view.VehicleRegistration, view.VehicleMakeModel ?? string.Empty);
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">{Enc(date)}</p></section>");
    }

    private static void AppendApprovedEarlier(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        if (view.ApprovedEarlier.Count == 0)
        {
            return;
        }

        sb.Append(CultureInfo.InvariantCulture, $"<section class=\"card\"><h2>{Enc(s.ApprovedEarlierSection)}</h2>");
        foreach (var item in view.ApprovedEarlier)
        {
            PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
        }

        sb.Append("</section>");
        PublicWorkHtml.AppendTotals(sb, [(s.ApprovedBeforeLabel, view.ApprovedBeforePaise)]);
    }

    /// <summary>"Estimate · This is not an invoice", in the page's language.</summary>
    private static void AppendNotInvoice(StringBuilder sb, WorkStrings s, string language)
    {
        var notInvoice = DocumentLocalizer.For(language).NotAnInvoice;
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"banner\">{Enc(s.EstimateTitle)} · {Enc(notInvoice)}</div>");
    }

    /// <summary>The rough total on the decide step: what this request asks for, the total with earlier work, and the promise.</summary>
    private static void AppendRoughTotal(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        var asked = view.Items.Sum(i => i.TotalPaise);
        PublicWorkHtml.AppendTotals(sb, [(s.NeedsApprovalLabel, asked), (s.TotalLabel, view.ApprovedBeforePaise + asked)]);
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">{Enc(s.FinalAmountPromise)}</p>");
    }

    private static void AppendCallGarage(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        var text = string.Format(CultureInfo.InvariantCulture, s.CallGarageFormat, view.WorkshopName, view.WorkshopPhone);
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">{Enc(text)}</p>");
    }

    private static void AppendHeading(StringBuilder sb, string title, string? workshopName)
    {
        if (!string.IsNullOrWhiteSpace(workshopName))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">{Enc(workshopName)}</p>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<h1>{Enc(title)}</h1>");
    }

    private static void AppendInput(StringBuilder sb, string name, string label, string type, int maxLength)
    {
        sb.Append(CultureInfo.InvariantCulture, $"<label for=\"{name}\">{Enc(label)}</label>");
        var mode = type == "tel" ? " inputmode=\"numeric\"" : string.Empty;
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<input id=\"{name}\" name=\"{name}\" type=\"{type}\"{mode} maxlength=\"{maxLength}\" autocomplete=\"off\" required />");
    }

    private static void AppendRadio(StringBuilder sb, string name, string value, string label, bool isChecked)
    {
        var check = isChecked ? " checked" : string.Empty;
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<label style=\"display:block;padding:8px 0\"><input type=\"radio\" name=\"{name}\" value=\"{value}\"{check} required /> ");
        sb.Append(Enc(label)).Append("</label>");
    }

    private static void Hidden(StringBuilder sb, string name, string value) =>
        sb.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" name=\"{Enc(name)}\" value=\"{Enc(value)}\" />");

    private static PricedLine Priced(PublicApprovalItem item) =>
        new(item.Kind, item.Description, item.Quantity, item.Unit, item.UnitPricePaise, item.TotalPaise);

    private static string Action(string token, string step) => $"/a/{Uri.EscapeDataString(token)}/{step}";

    private static string Enc(string value) => PublicDocumentHtmlRenderer.Enc(value);
}
