using System.Globalization;
using System.Text;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>One priced row as shown to the customer.</summary>
internal sealed record PricedLine(JobLineKind Kind, string Description, string Quantity, string Unit, long RatePaise, long TotalPaise)
{
    public static PricedLine From(EstimateLineSnapshot line) =>
        new(line.Kind, line.Description, line.Quantity, line.Unit, line.UnitPricePaise, line.TotalPaise);
}

/// <summary>HTML bodies for shared estimates and completion summaries. All text is encoded; amounts come from whole paise.</summary>
internal static class PublicWorkHtml
{
    public static void AppendWorkDocument(StringBuilder sb, DocumentStrings doc, WorkStrings work, FrozenDocumentContent content)
    {
        if (content.Estimate is { } estimate)
        {
            AppendParties(sb, doc, estimate.CustomerName, estimate.VehicleRegistration, estimate.VehicleMakeModel);
            AppendEstimateLines(sb, work, estimate.Lines, showStatus: true);
            AppendTotals(
                sb,
                [
                    (work.ApprovedBeforeLabel, estimate.ApprovedBeforePaise),
                    (work.NeedsApprovalLabel, estimate.NeedsApprovalPaise),
                    (work.TotalLabel, estimate.TotalPaise),
                ]);
            AppendChanges(sb, work, estimate);
            return;
        }

        if (content.Completion is { } completion)
        {
            AppendParties(sb, doc, completion.CustomerName, completion.VehicleRegistration, completion.VehicleMakeModel);
            AppendCompletion(sb, work, completion);
        }
    }

    public static void AppendEstimateLines(
        StringBuilder sb,
        WorkStrings work,
        IReadOnlyList<EstimateLineSnapshot> lines,
        bool showStatus)
    {
        if (lines.Count == 0)
        {
            return;
        }

        sb.Append("<section class=\"sheet\">");
        foreach (var line in lines)
        {
            var rowModifier = line.Status switch
            {
                LineApprovalStatus.Declined => " line-item--declined",
                LineApprovalStatus.Covered => " line-item--approved",
                _ => string.Empty,
            };
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"line-item{rowModifier}\">");
            AppendLineHead(sb, work, PricedLine.From(line));
            if (showStatus)
            {
                var (status, statusClass) = line.Status switch
                {
                    LineApprovalStatus.Declined => (work.StatusDeclined, "status-text--declined"),
                    LineApprovalStatus.Covered => (work.StatusApproved, "status-text--approved"),
                    _ => (work.StatusNeedsApproval, "status-text--pending"),
                };
                sb.Append(CultureInfo.InvariantCulture, $"<div class=\"status-text {statusClass}\">{Enc(status)}</div>");
            }

            AppendReasons(sb, work, line.ReasonNeeded, line.ImpactIfNotDone);
            sb.Append("</div>");
        }

        sb.Append("</section>");
    }

    public static void AppendLineHead(StringBuilder sb, WorkStrings work, PricedLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var kind = WorkLocalizer.Kind(work, line.Kind);
        var rate = WorkLocalizer.Money(line.RatePaise);
        sb.Append("<div class=\"line-head\"><div class=\"line-head__main\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"line-title\">{Enc(line.Description)}</span>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"line-meta\">{Enc(kind)} · {Enc(line.Quantity)} {Enc(line.Unit)} × {Enc(rate)}</div></div>");
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"line-amount\">{Enc(WorkLocalizer.Money(line.TotalPaise))}</div></div>");
    }

    public static void AppendReasons(StringBuilder sb, WorkStrings work, string? reason, string? impact)
    {
        var hasReason = !string.IsNullOrWhiteSpace(reason);
        var hasImpact = !string.IsNullOrWhiteSpace(impact);
        if (!hasReason && !hasImpact)
        {
            return;
        }

        var pairClass = hasReason && hasImpact ? " reasons--pair" : string.Empty;
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"reasons{pairClass}\">");
        if (hasReason)
        {
            sb.Append("<div class=\"reason-block\">");
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"reason-label\">{Enc(work.ReasonLabel)}</div>");
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"reason-val\">{Enc(reason!)}</div></div>");
        }

        if (hasImpact)
        {
            sb.Append("<div class=\"reason-block reason-block--impact\">");
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"reason-label\">{Enc(work.ImpactLabel)}</div>");
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"reason-val\">{Enc(impact!)}</div></div>");
        }

        sb.Append("</div>");
    }

    public static void AppendTotals(StringBuilder sb, IReadOnlyList<(string Label, long Paise)> rows, string? promise = null)
    {
        sb.Append("<section class=\"sheet\"><div class=\"totals-list\">");
        for (var i = 0; i < rows.Count; i++)
        {
            var (label, paise) = rows[i];
            var rowClass = i == rows.Count - 1 ? "total-row total-row--final" : "total-row";
            // Keep the two <span> elements adjacent: tests match "<span>Label</span><span>Amount</span>".
            sb.Append(
                CultureInfo.InvariantCulture,
                $"<div class=\"{rowClass}\"><span>{Enc(label)}</span><span>{Enc(WorkLocalizer.Money(paise))}</span></div>");
        }

        sb.Append("</div>");
        if (!string.IsNullOrWhiteSpace(promise))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"promise-bar\">{Enc(promise)}</div>");
        }

        sb.Append("</section>");
    }

    private static void AppendParties(StringBuilder sb, DocumentStrings doc, string customer, string registration, string? makeModel)
    {
        sb.Append("<section class=\"sheet\"><div class=\"sheet-pad\"><div class=\"grid\">");
        PublicDocumentHtmlRenderer.AppendKv(sb, doc.CustomerNameLabel, customer);
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"kv\"><div class=\"kv-label\">{Enc(doc.RegistrationLabel)}</div>");
        sb.Append("<div class=\"vehicle-main\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"plate\">{Enc(registration)}</span>");
        if (!string.IsNullOrWhiteSpace(makeModel))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<span class=\"vehicle-model\">{Enc(makeModel)}</span>");
        }

        sb.Append("</div></div></div></div></section>");
    }

    private static void AppendChanges(StringBuilder sb, WorkStrings work, EstimateContentV1 estimate)
    {
        if (estimate.Changes.Count == 0 || estimate.PreviousVersion is not { } previous)
        {
            return;
        }

        var heading = string.Format(CultureInfo.InvariantCulture, work.ChangesSectionFormat, previous);
        sb.Append(CultureInfo.InvariantCulture, $"<section class=\"sheet\"><div class=\"sheet-head\"><h2>{Enc(heading)}</h2></div>");
        sb.Append("<div class=\"sheet-pad\"><ul class=\"detail-list\">");
        foreach (var change in estimate.Changes)
        {
            var label = WorkLocalizer.Change(work, change.Change);
            sb.Append(CultureInfo.InvariantCulture, $"<li><strong>{Enc(label)}</strong>: {Enc(change.Description)}</li>");
        }

        sb.Append("</ul></div></section>");
    }

    private static void AppendCompletion(StringBuilder sb, WorkStrings work, CompletionContentV1 completion)
    {
        if (completion.Lines.Count > 0)
        {
            sb.Append("<section class=\"sheet\">");
            foreach (var line in completion.Lines)
            {
                sb.Append("<div class=\"line-item\">");
                AppendLineHead(
                    sb,
                    work,
                    new PricedLine(line.Kind, line.Description, line.ActualQuantity, line.Unit, line.UnitPricePaise, line.TotalPaise));
                sb.Append(
                    CultureInfo.InvariantCulture,
                    $"<div class=\"line-meta\">{Enc(work.ApprovedQuantityLabel)}: {Enc(line.ApprovedQuantity)} {Enc(line.Unit)}</div>");
                sb.Append("</div>");
            }

            sb.Append("</section>");
        }

        AppendTotals(
            sb,
            [
                (work.ApprovedTotalLabel, completion.ApprovedTotalPaise),
                (work.DifferenceLabel, completion.DifferencePaise),
                (work.TotalLabel, completion.TotalPaise),
            ]);
        if (completion.DifferenceReason is null
            && completion.ExternalBillNumber is null
            && completion.Declined.Count == 0
            && completion.NotDone.Count == 0)
        {
            return;
        }

        sb.Append("<section class=\"sheet\"><div class=\"sheet-pad\">");
        if (completion.DifferenceReason is { } reason)
        {
            PublicDocumentHtmlRenderer.AppendKv(sb, work.DifferenceReasonLabel, reason);
        }

        if (completion.ExternalBillNumber is { } bill)
        {
            PublicDocumentHtmlRenderer.AppendKv(sb, work.BillNumberLabel, bill);
        }

        AppendOther(sb, work.DeclinedSection, completion.Declined);
        AppendOther(sb, work.NotDoneSection, completion.NotDone);
        sb.Append("</div></section>");
    }

    private static void AppendOther(StringBuilder sb, string title, IReadOnlyList<CompletionOtherLine> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        sb.Append(CultureInfo.InvariantCulture, $"<h2 class=\"form-gap\">{Enc(title)}</h2><ul class=\"detail-list\">");
        foreach (var line in lines)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<li>{Enc(line.Description)}</li>");
        }

        sb.Append("</ul>");
    }

    private static string Enc(string value) => PublicDocumentHtmlRenderer.Enc(value);
}
