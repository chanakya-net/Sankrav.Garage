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
    private const string CheckIconSvg =
        "<svg class=\"choice-icon\" viewBox=\"0 0 20 20\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.75\" "
        + "stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">"
        + "<path d=\"M4.5 10.5 8 14l7.5-8\"/></svg>";

    private const string CrossIconSvg =
        "<svg class=\"choice-icon\" viewBox=\"0 0 20 20\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.75\" "
        + "stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">"
        + "<path d=\"M5.5 5.5l9 9M14.5 5.5l-9 9\"/></svg>";

    private const string AnsweredIconSvg =
        "<svg class=\"answered-icon\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.75\" "
        + "stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">"
        + "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M8.5 12.5 11 15l4.5-5.5\"/></svg>";

    private const string PhoneIconSvg =
        "<svg class=\"footer-icon\" viewBox=\"0 0 20 20\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.75\" "
        + "stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">"
        + "<path d=\"M4.5 3.5h3l1.5 3.5-2 1.5a10 10 0 0 0 4.5 4.5l1.5-2 3.5 1.5v3"
        + "a1.5 1.5 0 0 1-1.5 1.5A12.5 12.5 0 0 1 3 5a1.5 1.5 0 0 1 1.5-1.5Z\"/></svg>";

    public string Render(ApprovalPageModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var s = WorkLocalizer.For(model.Language);
        var narrow = model.Kind is ApprovalPageKind.Identity
            or ApprovalPageKind.Locked
            or ApprovalPageKind.Replaced
            or ApprovalPageKind.StaffBrowser
            or ApprovalPageKind.Unavailable;
        var sb = new StringBuilder(narrow ? "<main class=\"wrap wrap--narrow\">" : "<main class=\"wrap\">");
        string? topNotice = null;
        var title = model.Kind switch
        {
            ApprovalPageKind.Identity => AppendIdentity(sb, s, model),
            ApprovalPageKind.Decide when model.View is { } view => AppendDecide(sb, s, model, view, out topNotice),
            ApprovalPageKind.Confirm when model.View is { } view => AppendConfirm(sb, s, model, view, out topNotice),
            ApprovalPageKind.Answered => AppendAnswered(sb, s, model),
            ApprovalPageKind.Locked => AppendMessage(sb, s.LockedTitle, s.LockedBody, model.WorkshopName),
            ApprovalPageKind.Replaced => AppendMessage(sb, s.ReplacedTitle, s.ReplacedBody, model.WorkshopName),
            ApprovalPageKind.StaffBrowser => AppendMessage(sb, s.StaffBrowserTitle, s.StaffBrowserBody, null),
            _ => AppendMessage(sb, s.UnavailableTitle, s.UnavailableBody, model.WorkshopName),
        };
        sb.Append("</main>");
        return PublicDocumentHtmlRenderer.WrapPage(s.Language, title, sb.ToString(), topNotice);
    }

    private static string AppendIdentity(StringBuilder sb, WorkStrings s, ApprovalPageModel model)
    {
        sb.Append("<section class=\"sheet sheet--accent\"><div class=\"sheet-pad\">");
        AppendHeading(sb, s.PageTitle, model.WorkshopName);
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted form-gap\">{Enc(s.IdentityIntro)}</p>");
        if (model.ErrorKey is not null)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"error form-gap\" role=\"alert\">{Enc(s.WrongIdentity)}</div>");
        }

        sb.Append(
            CultureInfo.InvariantCulture,
            $"<form class=\"form-gap\" method=\"post\" action=\"{Enc(Action(model.Token, "verify"))}\">");
        AppendInput(sb, ApprovalFormFields.JobNumber, s.JobNumberInputLabel, "text", 20);
        AppendInput(sb, ApprovalFormFields.PhoneDigits, s.PhoneDigitsLabel, "tel", 6);
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"btn-stack\"><button class=\"btn\" type=\"submit\">{Enc(s.ContinueButton)}</button></div></form>");
        sb.Append("</div></section>");
        return s.PageTitle;
    }

    private static string AppendDecide(
        StringBuilder sb,
        WorkStrings s,
        ApprovalPageModel model,
        PublicApprovalView view,
        out string topNotice)
    {
        topNotice = BuildNotInvoiceNotice(s, model.Language);
        AppendSummary(sb, s, view);
        var draft = (model.Draft ?? []).ToDictionary(d => d.JobLineId);
        if (model.ErrorKey is { } error)
        {
            var text = error == "comment" ? s.CommentError : s.IncompleteError;
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"error\" role=\"alert\">{Enc(text)}</div>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<form method=\"post\" action=\"{Enc(Action(model.Token, "review"))}\">");
        if (view.Items.Count > 0)
        {
            sb.Append("<section class=\"sheet\">");
            foreach (var item in view.Items)
            {
                AppendDecisionItem(sb, s, item, draft.GetValueOrDefault(item.LineId));
            }

            sb.Append("</section>");
        }

        AppendApprovedEarlier(sb, s, view);
        AppendRoughTotal(sb, s, view);
        sb.Append("<section class=\"sheet\"><div class=\"sheet-pad\">");
        sb.Append(CultureInfo.InvariantCulture, $"<label class=\"field-label-strong\" for=\"c\">{Enc(s.CommentLabel)}</label>");
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">{Enc(s.CommentHint)}</p>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<textarea class=\"form-gap\" id=\"c\" name=\"{ApprovalFormFields.Comment}\" rows=\"3\" maxlength=\"500\" required>");
        sb.Append(Enc(model.Comment ?? string.Empty)).Append("</textarea>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"btn-stack\"><button class=\"btn\" type=\"submit\">{Enc(s.ReviewButton)}</button></div>");
        sb.Append("</div></section></form>");
        AppendCallGarage(sb, s, view);
        return s.PageTitle;
    }

    private static void AppendDecisionItem(StringBuilder sb, WorkStrings s, PublicApprovalItem item, ItemDecisionInput? chosen)
    {
        var id = item.LineId.ToString("N");
        sb.Append("<div class=\"line-item\"><fieldset class=\"line-fieldset\">");
        sb.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" name=\"{ApprovalFormFields.Item}\" value=\"{id}\" />");
        sb.Append("<legend class=\"line-legend\">");
        PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
        sb.Append("</legend>");
        PublicWorkHtml.AppendReasons(sb, s, item.ReasonNeeded, item.ImpactIfNotDone);
        var name = ApprovalFormFields.DecisionPrefix + id;
        sb.Append("<div class=\"choice-group\">");
        AppendChoice(sb, name, true, s.ApproveOption, chosen?.Decision == ApprovalLineDecision.Approved);
        AppendChoice(sb, name, false, s.DeclineOption, chosen?.Decision == ApprovalLineDecision.Declined);
        sb.Append("</div><div class=\"field\">");
        sb.Append(CultureInfo.InvariantCulture, $"<label for=\"n{id}\">{Enc(s.NoteLabel)}</label>");
        var note = Enc(chosen?.Note ?? string.Empty);
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<input id=\"n{id}\" name=\"{ApprovalFormFields.NotePrefix}{id}\" maxlength=\"200\" value=\"{note}\" />");
        sb.Append("</div></fieldset></div>");
    }

    private static string AppendConfirm(
        StringBuilder sb,
        WorkStrings s,
        ApprovalPageModel model,
        PublicApprovalView view,
        out string topNotice)
    {
        var draft = (model.Draft ?? []).ToDictionary(d => d.JobLineId);
        topNotice = BuildNotInvoiceNotice(s, model.Language);
        AppendConfirmMasthead(sb, s, view);
        var approved = view.Items.Where(i => draft.GetValueOrDefault(i.LineId)?.Decision == ApprovalLineDecision.Approved).ToList();
        var declined = view.Items.Where(i => draft.GetValueOrDefault(i.LineId)?.Decision == ApprovalLineDecision.Declined).ToList();
        AppendChosen(sb, s, s.StatusApproved, approved, draft, warning: null);
        if (declined.Count > 0)
        {
            AppendChosen(sb, s, s.StatusDeclined, declined, draft, warning: s.DeclinedConsequence);
        }

        PublicWorkHtml.AppendTotals(
            sb,
            [(s.ApprovedTotalLabel, view.ApprovedBeforePaise + approved.Sum(i => i.TotalPaise))],
            s.FinalAmountPromise);
        sb.Append("<section class=\"sheet\"><div class=\"sheet-pad\">");
        PublicDocumentHtmlRenderer.AppendKv(sb, s.CommentLabel, model.Comment ?? string.Empty);
        sb.Append(CultureInfo.InvariantCulture, $"<form method=\"post\" action=\"{Enc(Action(model.Token, "decision"))}\">");
        AppendHiddenDraft(sb, view, draft, model.Comment);
        var editAction = Enc(Action(model.Token, "review"));
        sb.Append("<div class=\"btn-stack btn-stack--pair\">");
        sb.Append(CultureInfo.InvariantCulture, $"<button class=\"btn\" type=\"submit\">{Enc(s.SubmitButton)}</button>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<button class=\"btn btn--secondary\" type=\"submit\" name=\"{ApprovalFormFields.Edit}\" "
            + $"value=\"1\" formaction=\"{editAction}\">");
        sb.Append(Enc(s.ChangeButton)).Append("</button></div></form></div></section>");
        AppendCallGarage(sb, s, view);
        return s.ConfirmTitle;
    }

    private static void AppendChosen(
        StringBuilder sb,
        WorkStrings s,
        string heading,
        List<PublicApprovalItem> items,
        Dictionary<Guid, ItemDecisionInput> draft,
        string? warning)
    {
        if (items.Count == 0)
        {
            return;
        }

        var isDeclined = warning is not null;
        var modifier = isDeclined ? " line-item--declined" : " line-item--approved";
        var headClass = isDeclined ? "sheet-head sheet-head--warn" : "sheet-head";
        sb.Append(CultureInfo.InvariantCulture, $"<section class=\"sheet\"><div class=\"{headClass}\"><h2>{Enc(heading)}</h2>");
        if (warning is not null)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"sheet-head__note\">{Enc(warning)}</p>");
        }

        sb.Append("</div>");
        foreach (var item in items)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"line-item{modifier}\">");
            PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
            PublicWorkHtml.AppendReasons(sb, s, null, isDeclined ? item.ImpactIfNotDone : null);
            if (draft.GetValueOrDefault(item.LineId)?.Note is { } note && !string.IsNullOrWhiteSpace(note))
            {
                sb.Append("<div class=\"form-gap\">");
                PublicDocumentHtmlRenderer.AppendKv(sb, s.NoteLabel, note);
                sb.Append("</div>");
            }

            sb.Append("</div>");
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
        sb.Append("<section class=\"sheet sheet--success\"><div class=\"sheet-pad\"><div class=\"answered-head\">");
        sb.Append(AnsweredIconSvg).Append("<div>");
        AppendHeading(sb, s.AnsweredTitle, model.WorkshopName);
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted form-gap\">{Enc(s.AnsweredBody)}</p></div></div></div></section>");
        if (model.View is { } view)
        {
            AppendSummary(sb, s, view, asSubheading: true);
            if (view.Items.Count > 0)
            {
                sb.Append("<section class=\"sheet\">");
                foreach (var item in view.Items)
                {
                    var isApproved = item.Decision == ApprovalLineDecision.Approved;
                    var rowMod = isApproved ? " line-item--approved" : " line-item--declined";
                    var statusClass = isApproved ? "status-text--approved" : "status-text--declined";
                    var status = isApproved ? s.StatusApproved : s.StatusDeclined;
                    sb.Append(CultureInfo.InvariantCulture, $"<div class=\"line-item{rowMod}\">");
                    PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
                    sb.Append(CultureInfo.InvariantCulture, $"<div class=\"status-text {statusClass}\">{Enc(status)}</div></div>");
                }

                sb.Append("</section>");
            }

            AppendCallGarage(sb, s, view);
        }

        return s.AnsweredTitle;
    }

    private static string AppendMessage(StringBuilder sb, string title, string body, string? workshopName)
    {
        sb.Append("<section class=\"sheet sheet--accent\"><div class=\"sheet-pad\">");
        AppendHeading(sb, title, workshopName);
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted form-gap\">{Enc(body)}</p></div></section>");
        return title;
    }

    private static void AppendSummary(StringBuilder sb, WorkStrings s, PublicApprovalView view, bool asSubheading = false)
    {
        var date = DocumentLocalizer.FormatWorkshopDateTime(view.EstimateDate, view.TimeZone);
        var heading = $"{s.EstimateTitle} v{view.EstimateVersion.ToString(CultureInfo.InvariantCulture)}";
        var sheetClass = asSubheading ? "sheet" : "sheet sheet--accent";
        var tag = asSubheading ? "h2" : "h1";
        sb.Append(CultureInfo.InvariantCulture, $"<section class=\"{sheetClass}\"><div class=\"sheet-pad\">");
        sb.Append("<div class=\"masthead-top\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"workshop-name\">{Enc(view.WorkshopName)}</span>");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"meta-date\">{Enc(date)}</span></div>");
        sb.Append(CultureInfo.InvariantCulture, $"<{tag}>{Enc(heading)}</{tag}></div>");
        AppendVehicleBand(sb, s, view);
        sb.Append("</section>");
    }

    private static void AppendConfirmMasthead(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        var date = DocumentLocalizer.FormatWorkshopDateTime(view.EstimateDate, view.TimeZone);
        sb.Append("<section class=\"sheet sheet--accent\"><div class=\"sheet-pad\">");
        sb.Append("<div class=\"masthead-top\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"workshop-name\">{Enc(view.WorkshopName)}</span>");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"meta-date\">{Enc(date)}</span></div>");
        sb.Append(CultureInfo.InvariantCulture, $"<h1>{Enc(s.ConfirmTitle)}</h1></div>");
        AppendVehicleBand(sb, s, view);
        sb.Append("</section>");
    }

    private static void AppendVehicleBand(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        sb.Append("<div class=\"vehicle-band\"><div class=\"vehicle-main\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"plate\">{Enc(view.VehicleRegistration)}</span>");
        if (!string.IsNullOrWhiteSpace(view.VehicleMakeModel))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<span class=\"vehicle-model\">{Enc(view.VehicleMakeModel)}</span>");
        }

        sb.Append("</div><div class=\"job-ref\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"job-ref__label\">{Enc(s.JobNumberInputLabel)}</span>");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"job-ref__num\">{Enc(view.JobNumber)}</span></div></div>");
    }

    private static void AppendApprovedEarlier(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        if (view.ApprovedEarlier.Count == 0)
        {
            return;
        }

        sb.Append(
            CultureInfo.InvariantCulture,
            $"<section class=\"sheet\"><div class=\"sheet-head\"><h2>{Enc(s.ApprovedEarlierSection)}</h2></div>");
        foreach (var item in view.ApprovedEarlier)
        {
            sb.Append("<div class=\"line-item line-item--approved\">");
            PublicWorkHtml.AppendLineHead(sb, s, Priced(item));
            sb.Append("</div>");
        }

        sb.Append("</section>");
        PublicWorkHtml.AppendTotals(sb, [(s.ApprovedBeforeLabel, view.ApprovedBeforePaise)]);
    }

    /// <summary>"Estimate · This is not an invoice", in the page's language.</summary>
    private static string BuildNotInvoiceNotice(WorkStrings s, string language)
    {
        var notInvoice = DocumentLocalizer.For(language).NotAnInvoice;
        return PublicDocumentHtmlRenderer.RenderNoticeBar(s.EstimateTitle, notInvoice);
    }

    /// <summary>The rough total on the decide step: what this request asks for, the total with earlier work, and the promise.</summary>
    private static void AppendRoughTotal(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        var asked = view.Items.Sum(i => i.TotalPaise);
        PublicWorkHtml.AppendTotals(
            sb,
            [(s.NeedsApprovalLabel, asked), (s.TotalLabel, view.ApprovedBeforePaise + asked)],
            s.FinalAmountPromise);
    }

    private static void AppendCallGarage(StringBuilder sb, WorkStrings s, PublicApprovalView view)
    {
        var dial = new string(view.WorkshopPhone.Where(c => char.IsAsciiDigit(c) || c == '+').ToArray());
        var phoneHtml = dial.Length > 0
            ? $"<a class=\"tel-link\" href=\"tel:{Enc(dial)}\">{Enc(view.WorkshopPhone)}</a>"
            : $"<span class=\"nowrap\">{Enc(view.WorkshopPhone)}</span>";
        var html = string.Format(
            CultureInfo.InvariantCulture,
            Enc(s.CallGarageFormat),
            Enc(view.WorkshopName),
            phoneHtml);
        sb.Append(CultureInfo.InvariantCulture, $"<footer class=\"garage-footer\">{PhoneIconSvg}<span>{html}</span></footer>");
    }

    private static void AppendHeading(StringBuilder sb, string title, string? workshopName)
    {
        if (!string.IsNullOrWhiteSpace(workshopName))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"workshop-name\">{Enc(workshopName)}</div>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<h1>{Enc(title)}</h1>");
    }

    private static void AppendInput(StringBuilder sb, string name, string label, string type, int maxLength)
    {
        sb.Append("<div class=\"field\">");
        sb.Append(CultureInfo.InvariantCulture, $"<label for=\"{name}\">{Enc(label)}</label>");
        var mode = type == "tel" ? " inputmode=\"numeric\"" : string.Empty;
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<input id=\"{name}\" name=\"{name}\" type=\"{type}\"{mode} maxlength=\"{maxLength}\" autocomplete=\"off\" required />");
        sb.Append("</div>");
    }

    private static void AppendChoice(
        StringBuilder sb,
        string name,
        bool isApprove,
        string label,
        bool isChecked)
    {
        var value = isApprove ? ApprovalFormFields.Approve : ApprovalFormFields.Decline;
        var modifier = isApprove ? "choice--approve" : "choice--decline";
        var iconSvg = isApprove ? CheckIconSvg : CrossIconSvg;
        var check = isChecked ? " checked" : string.Empty;
        sb.Append(CultureInfo.InvariantCulture, $"<label class=\"choice {modifier}\">");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<input class=\"choice-input\" type=\"radio\" name=\"{name}\" value=\"{value}\"{check} required />");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"choice-face\">{iconSvg}<span>{Enc(label)}</span></span></label>");
    }

    private static void Hidden(StringBuilder sb, string name, string value) =>
        sb.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" name=\"{Enc(name)}\" value=\"{Enc(value)}\" />");

    private static PricedLine Priced(PublicApprovalItem item) =>
        new(item.Kind, item.Description, item.Quantity, item.Unit, item.UnitPricePaise, item.TotalPaise);

    private static string Action(string token, string step) => $"/a/{Uri.EscapeDataString(token)}/{step}";

    private static string Enc(string value) => PublicDocumentHtmlRenderer.Enc(value);
}
