using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>PDF bodies for estimates and completion summaries. Every amount comes from the frozen content as whole paise.</summary>
internal static class QuestPdfWorkSections
{
    private const string MutedColor = "#475569";
    private const string BorderColor = "#CBD5E1";
    private const string SurfaceColor = "#F8FAFC";

    public static void ComposeEstimate(IContainer container, DocumentStrings doc, WorkStrings work, EstimateContentV1 estimate)
    {
        container.Column(col =>
        {
            col.Spacing(10);
            col.Item().Element(c => ComposeParties(c, doc, estimate.CustomerName, estimate.VehicleRegistration, estimate.VehicleMakeModel));
            col.Item().Table(table =>
            {
                DefineColumns(table);
                Header(table, work, work.QuantityLabel);
                foreach (var line in estimate.Lines)
                {
                    var status = line.Status switch
                    {
                        LineApprovalStatus.Declined => work.StatusDeclined,
                        LineApprovalStatus.Covered => work.StatusApproved,
                        _ => work.StatusNeedsApproval,
                    };
                    var change = line.Change is EstimateLineChange.Unchanged ? string.Empty : WorkLocalizer.Change(work, line.Change);
                    var detail = string.Join(" · ", new[] { WorkLocalizer.Kind(work, line.Kind), status, change }.Where(s => s.Length > 0));
                    Row(table, PricedLine.From(line), detail);
                    if (line.NeedsApproval && (line.ReasonNeeded is not null || line.ImpactIfNotDone is not null))
                    {
                        table.Cell().ColumnSpan(4).PaddingLeft(8).PaddingBottom(4).Column(reasons =>
                        {
                            AddReason(reasons, work.ReasonLabel, line.ReasonNeeded);
                            AddReason(reasons, work.ImpactLabel, line.ImpactIfNotDone);
                        });
                    }
                }
            });

            col.Item().AlignRight().Column(totals =>
            {
                totals.Spacing(2);
                TotalRow(totals, work.ApprovedBeforeLabel, estimate.ApprovedBeforePaise, bold: false);
                TotalRow(totals, work.NeedsApprovalLabel, estimate.NeedsApprovalPaise, bold: false);
                TotalRow(totals, work.TotalLabel, estimate.TotalPaise, bold: true);
            });

            if (estimate.Changes.Count > 0 && estimate.PreviousVersion is { } previous)
            {
                col.Item().Element(c => ComposeChanges(c, work, estimate, previous));
            }
        });
    }

    public static void ComposeCompletion(IContainer container, DocumentStrings doc, WorkStrings work, CompletionContentV1 completion)
    {
        container.Column(col =>
        {
            col.Spacing(10);
            col.Item().Element(c =>
                ComposeParties(c, doc, completion.CustomerName, completion.VehicleRegistration, completion.VehicleMakeModel));
            col.Item().Table(table =>
            {
                DefineColumns(table);
                Header(table, work, work.UsedQuantityLabel);
                foreach (var line in completion.Lines)
                {
                    var detail = $"{WorkLocalizer.Kind(work, line.Kind)} · {work.ApprovedQuantityLabel}: {line.ApprovedQuantity}";
                    Row(
                        table,
                        new PricedLine(line.Kind, line.Description, line.ActualQuantity, line.Unit, line.UnitPricePaise, line.TotalPaise),
                        detail);
                }
            });

            col.Item().AlignRight().Column(totals =>
            {
                totals.Spacing(2);
                TotalRow(totals, work.ApprovedTotalLabel, completion.ApprovedTotalPaise, bold: false);
                TotalRow(totals, work.DifferenceLabel, completion.DifferencePaise, bold: false);
                TotalRow(totals, work.TotalLabel, completion.TotalPaise, bold: true);
            });

            if (completion.DifferenceReason is { } reason)
            {
                col.Item().Column(c => AddReason(c, work.DifferenceReasonLabel, reason));
            }

            if (completion.ExternalBillNumber is { } bill)
            {
                col.Item().Text($"{work.BillNumberLabel}: {bill}").SemiBold();
            }

            AddOtherList(col, work.DeclinedSection, completion.Declined);
            AddOtherList(col, work.NotDoneSection, completion.NotDone);
        });
    }

    private static void ComposeParties(IContainer container, DocumentStrings doc, string customer, string registration, string? makeModel)
    {
        container.Background(SurfaceColor).Border(1).BorderColor(BorderColor).Padding(8).Row(row =>
        {
            row.RelativeItem().Text(t =>
            {
                t.Span($"{doc.CustomerNameLabel}: ").SemiBold().FontColor(MutedColor);
                t.Span(customer);
            });
            row.RelativeItem().Text(t =>
            {
                t.Span($"{doc.RegistrationLabel}: ").SemiBold().FontColor(MutedColor);
                t.Span(makeModel is null ? registration : $"{registration} · {makeModel}");
            });
        });
    }

    private static void DefineColumns(TableDescriptor table) =>
        table.ColumnsDefinition(columns =>
        {
            columns.RelativeColumn(5);
            columns.RelativeColumn(2);
            columns.RelativeColumn(2);
            columns.RelativeColumn(2);
        });

    private static void Header(TableDescriptor table, WorkStrings work, string quantityLabel)
    {
        foreach (var label in new[] { work.ItemLabel, quantityLabel, work.RateLabel, work.AmountLabel })
        {
            table.Cell().BorderBottom(1).BorderColor(BorderColor).PaddingVertical(4).Text(label).SemiBold().FontColor(MutedColor);
        }
    }

    private static void Row(TableDescriptor table, PricedLine line, string detail)
    {
        table.Cell().PaddingVertical(3).Column(c =>
        {
            c.Item().Text(line.Description);
            c.Item().Text(detail).FontSize(8).FontColor(MutedColor);
        });
        table.Cell().PaddingVertical(3).Text($"{line.Quantity} {line.Unit}");
        table.Cell().PaddingVertical(3).Text(WorkLocalizer.Money(line.RatePaise));
        table.Cell().PaddingVertical(3).AlignRight().Text(WorkLocalizer.Money(line.TotalPaise));
    }

    private static void AddReason(ColumnDescriptor col, string label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        col.Item().Text(t =>
        {
            t.Span($"{label}: ").SemiBold().FontSize(8).FontColor(MutedColor);
            t.Span(text).FontSize(8);
        });
    }

    private static void TotalRow(ColumnDescriptor col, string label, long paise, bool bold)
    {
        col.Item().Row(row =>
        {
            row.ConstantItem(160).AlignRight().Text($"{label}:").FontColor(MutedColor);
            var value = row.ConstantItem(90).AlignRight().Text(WorkLocalizer.Money(paise));
            if (bold)
            {
                value.Bold();
            }
        });
    }

    private static void ComposeChanges(IContainer container, WorkStrings work, EstimateContentV1 estimate, int previous)
    {
        container.Border(1).BorderColor(BorderColor).Padding(8).Column(col =>
        {
            col.Spacing(2);
            col.Item().Text(string.Format(System.Globalization.CultureInfo.InvariantCulture, work.ChangesSectionFormat, previous)).Bold();
            foreach (var change in estimate.Changes)
            {
                col.Item().Text($"{WorkLocalizer.Change(work, change.Change)}: {change.Description}").FontSize(9);
            }
        });
    }

    private static void AddOtherList(ColumnDescriptor col, string title, IReadOnlyList<CompletionOtherLine> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        col.Item().Column(inner =>
        {
            inner.Spacing(2);
            inner.Item().Text(title).Bold();
            foreach (var line in lines)
            {
                inner.Item().Text($"• {line.Description}").FontSize(9);
            }
        });
    }
}
