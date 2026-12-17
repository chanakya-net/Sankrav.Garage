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
        sb.Append("<section class=\"card\">");
        foreach (var line in lines)
        {
            AppendLineHead(sb, work, PricedLine.From(line));
            if (showStatus)
            {
                var status = line.Status switch
                {
                    LineApprovalStatus.Declined => work.StatusDeclined,
                    LineApprovalStatus.Covered => work.StatusApproved,
                    _ => work.StatusNeedsApproval,
                };
                sb.Append(CultureInfo.InvariantCulture, $"<div class=\"muted\">{Enc(status)}</div>");
            }

            AppendReasons(sb, work, line.ReasonNeeded, line.ImpactIfNotDone);
            sb.Append("<hr style=\"border:0;border-top:1px solid #e2e8f0;margin:10px 0\" />");
        }

        sb.Append("</section>");
    }

    public static void AppendLineHead(StringBuilder sb, WorkStrings work, PricedLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var kind = WorkLocalizer.Kind(work, line.Kind);
        var rate = WorkLocalizer.Money(line.RatePaise);
        sb.Append("<div style=\"display:flex;justify-content:space-between;gap:12px\">");
        sb.Append(CultureInfo.InvariantCulture, $"<div><strong>{Enc(line.Description)}</strong>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"muted\">{Enc(kind)} · {Enc(line.Quantity)} {Enc(line.Unit)} × {Enc(rate)}</div></div>");
        sb.Append(CultureInfo.InvariantCulture, $"<div><strong>{Enc(WorkLocalizer.Money(line.TotalPaise))}</strong></div></div>");
    }

    public static void AppendReasons(StringBuilder sb, WorkStrings work, string? reason, string? impact)
    {
        if (!string.IsNullOrWhiteSpace(reason))
        {
            PublicDocumentHtmlRenderer.AppendKv(sb, work.ReasonLabel, reason);
        }

        if (!string.IsNullOrWhiteSpace(impact))
        {
            PublicDocumentHtmlRenderer.AppendKv(sb, work.ImpactLabel, impact);
        }
    }

    public static void AppendTotals(StringBuilder sb, IReadOnlyList<(string Label, long Paise)> rows)
    {
        sb.Append("<section class=\"card\">");
        for (var i = 0; i < rows.Count; i++)
        {
            var (label, paise) = rows[i];
            var weight = i == rows.Count - 1 ? "700" : "400";
            sb.Append(
                CultureInfo.InvariantCulture,
                $"<div style=\"display:flex;justify-content:space-between;font-weight:{weight}\"><span>{Enc(label)}</span>");
            sb.Append(CultureInfo.InvariantCulture, $"<span>{Enc(WorkLocalizer.Money(paise))}</span></div>");
        }

        sb.Append("</section>");
    }

    private static void AppendParties(StringBuilder sb, DocumentStrings doc, string customer, string registration, string? makeModel)
    {
        sb.Append("<section class=\"card\"><div class=\"grid\">");
        PublicDocumentHtmlRenderer.AppendKv(sb, doc.CustomerNameLabel, customer);
        PublicDocumentHtmlRenderer.AppendKv(sb, doc.RegistrationLabel, makeModel is null ? registration : $"{registration} · {makeModel}");
        sb.Append("</div></section>");
    }

    private static void AppendChanges(StringBuilder sb, WorkStrings work, EstimateContentV1 estimate)
    {
        if (estimate.Changes.Count == 0 || estimate.PreviousVersion is not { } previous)
        {
            return;
        }

        sb.Append("<section class=\"card\">");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<h2>{Enc(string.Format(CultureInfo.InvariantCulture, work.ChangesSectionFormat, previous))}</h2><ul>");
        foreach (var change in estimate.Changes)
        {
            var label = WorkLocalizer.Change(work, change.Change);
            sb.Append(CultureInfo.InvariantCulture, $"<li>{Enc(label)}: {Enc(change.Description)}</li>");
        }

        sb.Append("</ul></section>");
    }

    private static void AppendCompletion(StringBuilder sb, WorkStrings work, CompletionContentV1 completion)
    {
        sb.Append("<section class=\"card\">");
        foreach (var line in completion.Lines)
        {
            AppendLineHead(
                sb,
                work,
                new PricedLine(line.Kind, line.Description, line.ActualQuantity, line.Unit, line.UnitPricePaise, line.TotalPaise));
            sb.Append(
                CultureInfo.InvariantCulture,
                $"<div class=\"muted\">{Enc(work.ApprovedQuantityLabel)}: {Enc(line.ApprovedQuantity)} {Enc(line.Unit)}</div>");
            sb.Append("<hr style=\"border:0;border-top:1px solid #e2e8f0;margin:10px 0\" />");
        }

        sb.Append("</section>");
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

        sb.Append("<section class=\"card\">");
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
        sb.Append("</section>");
    }

    private static void AppendOther(StringBuilder sb, string title, IReadOnlyList<CompletionOtherLine> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        sb.Append(CultureInfo.InvariantCulture, $"<h2>{Enc(title)}</h2><ul>");
        foreach (var line in lines)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<li>{Enc(line.Description)}</li>");
        }

        sb.Append("</ul>");
    }

    private static string Enc(string value) => PublicDocumentHtmlRenderer.Enc(value);
}
