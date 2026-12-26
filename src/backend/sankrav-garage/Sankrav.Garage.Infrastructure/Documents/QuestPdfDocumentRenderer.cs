using System.Globalization;
using System.Reflection;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Domain.Documents;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>
/// Renders frozen customer documents to A4 PDF using QuestPDF (Skia + HarfBuzz) with bundled
/// Google Noto Sans fonts for all 9 supported Indian languages (defaulting to English),
/// plus server-rendered public HTML.
/// </summary>
public sealed class QuestPdfDocumentRenderer : IDocumentRenderer
{
    private const string PrimaryColor = "#1E293B";
    private const string MutedColor = "#475569";
    private const string BorderColor = "#CBD5E1";
    private const string BannerBgColor = "#FEF3C7";
    private const string BannerTextColor = "#92400E";
    private const string SurfaceColor = "#F8FAFC";

    private static readonly string[] AllFontFamilies =
    [
        "Noto Sans",
        "Noto Sans Devanagari",
        "Noto Sans Tamil",
        "Noto Sans Telugu",
        "Noto Sans Bengali",
        "Noto Sans Malayalam",
        "Noto Sans Kannada",
        "Noto Sans Gujarati",
    ];

    private static readonly Lazy<bool> FontsReady = new(InitializeFonts, LazyThreadSafetyMode.ExecutionAndPublication);

    public byte[] RenderPdf(DocumentRenderModel model, IReadOnlyList<DocumentPhotoAsset> photos)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(photos);
        _ = FontsReady.Value;

        var strings = DocumentLocalizer.For(model.Language);
        var fontStack = BuildFontStack(strings.FontFamily);
        var workshop = WorkshopOf(model);
        var createdDisplay = DocumentLocalizer.FormatWorkshopDateTime(model.CreatedAt, workshop.TimeZone);

        var pdf = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                page.DefaultTextStyle(style => style
                    .FontFamily(fontStack)
                    .FontSize(10)
                    .FontColor(PrimaryColor));

                page.Header().Element(header => ComposeHeader(header, strings, model, createdDisplay));
                page.Content().PaddingVertical(10).Element(body => ComposeContent(body, strings, model, photos));
                page.Footer().Element(footer => ComposeFooter(footer, strings, model));
            });
        });

        return pdf.GeneratePdf();
    }

    public string RenderPublicCodePromptHtml(string rawToken, string maskedEmail, string language, string? errorMessage = null)
    {
        ArgumentNullException.ThrowIfNull(maskedEmail);
        return PublicDocumentHtmlRenderer.RenderCodePrompt(rawToken, maskedEmail, language, errorMessage);
    }

    public string RenderPublicDocumentHtml(
        string rawToken,
        DocumentRenderModel model,
        IReadOnlyList<DocumentPhotoLink> photos,
        bool pdfReady)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(photos);
        return PublicDocumentHtmlRenderer.RenderDocument(rawToken, model, photos, pdfReady);
    }

    public string RenderPublicUnavailableHtml(string language) =>
        PublicDocumentHtmlRenderer.RenderUnavailable(language);

    public string RenderPublicPdfNotReadyHtml(string rawToken, string language) =>
        PublicDocumentHtmlRenderer.RenderPdfNotReady(rawToken, language);

    private static void ComposeHeader(
        IContainer container,
        DocumentStrings strings,
        DocumentRenderModel model,
        string createdDisplay)
    {
        var workshop = WorkshopOf(model);
        container.Column(col =>
        {
            col.Spacing(6);
            col.Item()
                .Background(BannerBgColor)
                .Border(1)
                .BorderColor("#F59E0B")
                .PaddingVertical(5)
                .PaddingHorizontal(10)
                .AlignCenter()
                .Text(strings.NotAnInvoice)
                .SemiBold()
                .FontSize(10)
                .FontColor(BannerTextColor);

            col.Item().Row(row =>
            {
                row.RelativeItem().Column(left =>
                {
                    left.Spacing(2);
                    left.Item().Text(workshop.Name).Bold().FontSize(15);
                    left.Item().Text(workshop.Address).FontSize(9).FontColor(MutedColor);
                    left.Item().Text(workshop.Phone).FontSize(9).FontColor(MutedColor);
                });

                row.ConstantItem(190).AlignRight().Column(right =>
                {
                    right.Spacing(2);
                    right.Item().AlignRight().Text(TitleOf(strings, model)).Bold().FontSize(12);
                    right.Item().AlignRight().Text($"{strings.JobNumberLabel}: #{model.Content.JobNumber}").SemiBold();
                    right.Item().AlignRight()
                        .Text($"{strings.VersionLabel} {model.Version} · {createdDisplay}")
                        .FontSize(9)
                        .FontColor(MutedColor);
                });
            });

            col.Item().LineHorizontal(1).LineColor(BorderColor);
        });
    }

    private static void ComposeContent(
        IContainer container,
        DocumentStrings strings,
        DocumentRenderModel model,
        IReadOnlyList<DocumentPhotoAsset> photos)
    {
        if (model.Content.Estimate is { } estimate)
        {
            QuestPdfWorkSections.ComposeEstimate(container, strings, WorkLocalizer.For(model.Language), estimate);
            return;
        }

        if (model.Content.Completion is { } completion)
        {
            QuestPdfWorkSections.ComposeCompletion(container, strings, WorkLocalizer.For(model.Language), completion);
            return;
        }

        var intake = model.Content.Intake!;
        container.Column(col =>
        {
            col.Spacing(10);
            col.Item().Row(row =>
            {
                row.Spacing(10);
                row.RelativeItem().Element(c => ComposeCustomerVehicleBox(c, strings.CustomerSection,
                [
                    (strings.CustomerNameLabel, intake.CustomerName),
                    (strings.CustomerPhoneLabel, intake.CustomerPhone),
                    (strings.DateLabel, DocumentLocalizer.FormatWorkshopDateTime(intake.JobOpenedAt, intake.Workshop.TimeZone)),
                ]));

                row.RelativeItem().Element(c => ComposeCustomerVehicleBox(c, strings.VehicleSection,
                [
                    (strings.RegistrationLabel, intake.VehicleRegistration),
                    (strings.MakeModelLabel, intake.VehicleMakeModel ?? strings.NotRecorded),
                    (strings.ExpectedHandoverLabel, intake.ExpectedHandover?.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)
                        ?? strings.NotRecorded),
                ]));
            });

            col.Item().Element(c => ComposeIntakeSection(c, strings, model));

            if (photos.Count > 0)
            {
                col.Item().Element(c => ComposePhotosSection(c, strings, intake.Workshop.TimeZone, photos));
            }
        });
    }

    private static void ComposeCustomerVehicleBox(
        IContainer container,
        string title,
        IReadOnlyList<(string Label, string Value)> rows)
    {
        container
            .Background(SurfaceColor)
            .Border(1)
            .BorderColor(BorderColor)
            .Padding(10)
            .Column(col =>
            {
                col.Spacing(4);
                col.Item().Text(title).Bold().FontSize(11);
                foreach (var (label, value) in rows)
                {
                    col.Item().Text(text =>
                    {
                        text.Span($"{label}: ").SemiBold().FontColor(MutedColor);
                        text.Span(value);
                    });
                }
            });
    }

    private static void ComposeIntakeSection(IContainer container, DocumentStrings strings, DocumentRenderModel model)
    {
        var intake = model.Content.Intake!;
        var odometer = intake.OdometerKm.HasValue
            ? $"{intake.OdometerKm.Value.ToString("N0", CultureInfo.InvariantCulture)} {strings.OdometerUnit}"
            : strings.NotRecorded;
        var fuel = DocumentLocalizer.FormatFuel(strings, intake.FuelLevel);

        container
            .Border(1)
            .BorderColor(BorderColor)
            .Padding(10)
            .Column(col =>
            {
                col.Spacing(6);
                col.Item().Text(strings.IntakeSection).Bold().FontSize(11);
                col.Item().Row(row =>
                {
                    row.RelativeItem().Text(t =>
                    {
                        t.Span($"{strings.OdometerLabel}: ").SemiBold().FontColor(MutedColor);
                        t.Span(odometer);
                    });
                    row.RelativeItem().Text(t =>
                    {
                        t.Span($"{strings.FuelLevelLabel}: ").SemiBold().FontColor(MutedColor);
                        t.Span(fuel);
                    });
                });

                AddDetailRow(col, strings.ComplaintLabel, intake.Complaint, strings.NotRecorded);
                AddDetailRow(col, strings.RequestedWorkLabel, intake.RequestedWork, strings.NotRecorded);
                AddDetailRow(col, strings.BelongingsLabel, intake.Belongings, strings.NotRecorded);
                AddDetailRow(col, strings.ExistingDamageLabel, intake.ExistingDamage, strings.NotRecorded);
                if (intake.RoughEstimatePaise is { } estimate)
                {
                    AddDetailRow(col, strings.RoughEstimateLabel, WorkLocalizer.Money(estimate), strings.NotRecorded);
                }
            });
    }

    private static void AddDetailRow(ColumnDescriptor col, string label, string? value, string fallback)
    {
        col.Item().Column(inner =>
        {
            inner.Spacing(1);
            inner.Item().Text(label).SemiBold().FontSize(9).FontColor(MutedColor);
            inner.Item().Text(string.IsNullOrWhiteSpace(value) ? fallback : value);
        });
    }

    private static void ComposePhotosSection(
        IContainer container,
        DocumentStrings strings,
        string timeZone,
        IReadOnlyList<DocumentPhotoAsset> photos)
    {
        container.Column(col =>
        {
            col.Spacing(8);
            col.Item().Text(strings.PhotosSection).Bold().FontSize(11);
            for (var i = 0; i < photos.Count; i += 2)
            {
                var left = photos[i];
                var right = i + 1 < photos.Count ? photos[i + 1] : null;
                col.Item().ShowEntire().Row(row =>
                {
                    row.Spacing(10);
                    row.RelativeItem().Element(c => ComposePhotoCard(c, strings, timeZone, left));
                    if (right is not null)
                    {
                        row.RelativeItem().Element(c => ComposePhotoCard(c, strings, timeZone, right));
                    }
                    else
                    {
                        row.RelativeItem();
                    }
                });
            }
        });
    }

    private static void ComposePhotoCard(
        IContainer container,
        DocumentStrings strings,
        string timeZone,
        DocumentPhotoAsset photo)
    {
        container
            .Border(1)
            .BorderColor(BorderColor)
            .Padding(6)
            .Column(col =>
            {
                col.Spacing(4);
                col.Item().MaxHeight(180).AlignCenter().Image(photo.Bytes).FitArea();
                col.Item().Text(DocumentLocalizer.PhotoKindLabel(strings, photo.Kind)).SemiBold().FontSize(9);
                col.Item().Text(DocumentLocalizer.FormatWorkshopDateTime(photo.TakenAt, timeZone))
                    .FontSize(8)
                    .FontColor(MutedColor);
            });
    }

    private static void ComposeFooter(IContainer container, DocumentStrings strings, DocumentRenderModel model)
    {
        container.Column(col =>
        {
            col.Spacing(4);
            col.Item().LineHorizontal(1).LineColor(BorderColor);
            col.Item().Row(row =>
            {
                row.RelativeItem().Text($"{strings.NotAnInvoice} · {TitleOf(strings, model)} · {strings.VersionLabel} {model.Version}")
                    .FontSize(8)
                    .FontColor(MutedColor);
                row.ConstantItem(80).AlignRight().Text(text =>
                {
                    text.DefaultTextStyle(s => s.FontSize(8).FontColor(MutedColor));
                    text.CurrentPageNumber();
                    text.Span(" / ");
                    text.TotalPages();
                });
            });
        });
    }

    internal static WorkshopReceiptSnapshot WorkshopOf(DocumentRenderModel model) =>
        model.Content.Intake?.Workshop
        ?? model.Content.Estimate?.Workshop
        ?? model.Content.Completion?.Workshop
        ?? throw new InvalidOperationException("Document content is empty.");

    internal static string TitleOf(DocumentStrings strings, DocumentRenderModel model)
    {
        if (model.Content.Estimate is not null)
        {
            return WorkLocalizer.For(model.Language).EstimateTitle;
        }

        return model.Content.Completion is not null ? WorkLocalizer.For(model.Language).CompletionTitle : strings.ReceiptTitle;
    }

    private static bool InitializeFonts()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is not null)
            {
                FontManager.RegisterFontFromStream(stream);
            }
        }

        return true;
    }

    private static string[] BuildFontStack(string primary)
    {
        var list = new List<string>(AllFontFamilies.Length + 1) { primary };
        foreach (var family in AllFontFamilies)
        {
            if (!string.Equals(family, primary, StringComparison.Ordinal))
            {
                list.Add(family);
            }
        }

        return [.. list];
    }
}
