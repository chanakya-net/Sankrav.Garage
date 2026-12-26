using System.Globalization;
using System.Net;
using System.Text;
using Sankrav.Garage.Application.Abstractions.Documents;

namespace Sankrav.Garage.Infrastructure.Documents;

/// <summary>
/// Server-rendered, zero-JavaScript, mobile-friendly HTML5 pages for <c>/d/{token}</c>.
/// Every dynamic value is HTML-encoded to eliminate XSS, and no PWA or service worker ever loads here.
/// </summary>
internal static class PublicDocumentHtmlRenderer
{
    private const string StylesResourceName = "Sankrav.Garage.Infrastructure.Documents.PublicPageStyles.css";
    private const string InfoIconSvg =
        "<svg class=\"notice-icon\" viewBox=\"0 0 20 20\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.75\" "
        + "stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">"
        + "<circle cx=\"10\" cy=\"10\" r=\"8\"/><path d=\"M10 9v5\"/><path d=\"M10 6.5h.01\"/></svg>";

    private static readonly string SharedStyles = LoadSharedStyles();

    public static string RenderUnavailable(string language)
    {
        var s = DocumentLocalizer.For(language);
        var body = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <main class="wrap wrap--narrow">
              <section class="sheet sheet--accent"><div class="sheet-pad">
                <h1>{Enc(s.LinkUnavailableTitle)}</h1>
                <p class="muted form-gap">{Enc(s.LinkUnavailableBody)}</p>
              </div></section>
            </main>
            """);
        return WrapPage(s.Language, s.LinkUnavailableTitle, body);
    }

    public static string RenderCodePrompt(string rawToken, string maskedEmail, string language, string? errorKey = null)
    {
        var s = DocumentLocalizer.For(language);
        var errorHtml = errorKey switch
        {
            "wrong" => $"<div class=\"error\" role=\"alert\">{Enc(s.WrongCodeError)}</div>",
            "locked_hourly" => $"<div class=\"error\" role=\"alert\">{Enc(s.LockedHourlyError)}</div>",
            "locked_resend" => $"<div class=\"error\" role=\"alert\">{Enc(s.LockedResendError)}</div>",
            _ => string.Empty,
        };
        var action = $"/d/{Uri.EscapeDataString(rawToken)}/open";
        // A code sent by WhatsApp shows a phone number here, so nothing on the page may mention an email.
        var isEmail = maskedEmail.Contains('@', StringComparison.Ordinal);
        var title = isEmail ? s.CodePromptTitle : s.CodeInputLabel;
        // An emailed code can be six digits or eight characters, so the page gives no hint about its form.
        var hint = isEmail ? "inputmode=\"text\"" : "inputmode=\"numeric\" placeholder=\"000000\"";
        var spamHint = isEmail ? $"<p class=\"muted form-gap\">{Enc(s.CheckSpamHint)}</p>" : string.Empty;
        var body = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <main class="wrap wrap--narrow">
              <section class="sheet sheet--accent"><div class="sheet-pad">
                <h1>{Enc(title)}</h1>
                <p class="muted form-gap">{Enc(s.CodePromptSubtitle)}: <strong>{Enc(maskedEmail)}</strong></p>
                {errorHtml}
                <form class="form-gap" method="post" action="{Enc(action)}" autocomplete="off">
                  <div class="field">
                    <label for="access-code">{Enc(s.CodeInputLabel)}</label>
                    <input class="code-input" id="access-code" name="code" type="text" {hint}
                           maxlength="16" required />
                  </div>
                  <div class="btn-stack">
                    <button class="btn" type="submit">{Enc(s.CodeSubmitButton)}</button>
                  </div>
                </form>
                {spamHint}
                <p class="muted">{Enc(s.LostCodeHint)}</p>
              </div></section>
            </main>
            """);
        return WrapPage(s.Language, title, body);
    }

    public static string RenderPdfNotReady(string rawToken, string language)
    {
        var s = DocumentLocalizer.For(language);
        var backUrl = $"/d/{Uri.EscapeDataString(rawToken)}";
        var body = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <main class="wrap wrap--narrow">
              <section class="sheet sheet--accent"><div class="sheet-pad">
                <h1>{Enc(s.ReceiptTitle)}</h1>
                <p class="muted form-gap">{Enc(s.PdfNotReady)}</p>
                <div class="btn-stack">
                  <a class="btn" href="{Enc(backUrl)}">{Enc(s.CodeSubmitButton)}</a>
                </div>
              </div></section>
            </main>
            """);
        return WrapPage(s.Language, s.ReceiptTitle, body);
    }

    public static string RenderDocument(
        string rawToken,
        DocumentRenderModel model,
        IReadOnlyList<DocumentPhotoLink> photos,
        bool pdfReady)
    {
        var s = DocumentLocalizer.For(model.Language);
        var workshop = QuestPdfDocumentRenderer.WorkshopOf(model);
        var title = QuestPdfDocumentRenderer.TitleOf(s, model);
        var createdDisplay = DocumentLocalizer.FormatWorkshopDateTime(model.CreatedAt, workshop.TimeZone);
        var pdfHref = $"/d/{Uri.EscapeDataString(rawToken)}/pdf";

        var sb = new StringBuilder(2048);
        sb.Append("<main class=\"wrap\">");
        sb.Append("<section class=\"sheet sheet--accent\"><div class=\"sheet-pad\">");
        sb.Append("<div class=\"masthead-top\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"workshop-name\">{Enc(workshop.Name)}</span>");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"meta-date\">{Enc(createdDisplay)}</span></div>");
        sb.Append(CultureInfo.InvariantCulture, $"<h1>{Enc(title)}</h1>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<p class=\"muted\">{Enc(workshop.Address)} · {Enc(workshop.Phone)}</p>");
        sb.Append("<hr class=\"doc-divider\" />");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"masthead-top\"><span><strong>{Enc(s.JobNumberLabel)} #{Enc(model.Content.JobNumber)}</strong></span>");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"meta-date\">{Enc(s.VersionLabel)} {model.Version}</span></div>");
        if (pdfReady)
        {
            sb.Append(
                CultureInfo.InvariantCulture,
                $"<div class=\"btn-stack\"><a class=\"btn\" href=\"{Enc(pdfHref)}\">{Enc(s.DownloadPdf)}</a></div>");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted form-gap\">{Enc(s.PdfNotReady)}</p>");
        }

        sb.Append("</div></section>");
        if (model.Content.Intake is { } intake)
        {
            AppendIntake(sb, s, intake, photos);
        }
        else
        {
            PublicWorkHtml.AppendWorkDocument(sb, s, WorkLocalizer.For(model.Language), model.Content);
        }

        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"garage-footer\">{Enc(s.NotAnInvoice)}</p>");
        sb.Append("</main>");
        return WrapPage(s.Language, $"{title} #{model.Content.JobNumber}", sb.ToString(), RenderNoticeBar(s.NotAnInvoice));
    }

    private static void AppendIntake(
        StringBuilder sb,
        DocumentStrings s,
        Domain.Documents.IntakeReceiptContentV1 intake,
        IReadOnlyList<DocumentPhotoLink> photos)
    {
        var openedDisplay = DocumentLocalizer.FormatWorkshopDateTime(intake.JobOpenedAt, intake.Workshop.TimeZone);
        var handover = intake.ExpectedHandover?.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) ?? s.NotRecorded;
        var odometer = intake.OdometerKm.HasValue
            ? $"{intake.OdometerKm.Value.ToString("N0", CultureInfo.InvariantCulture)} {s.OdometerUnit}"
            : s.NotRecorded;
        var fuel = DocumentLocalizer.FormatFuel(s, intake.FuelLevel);
        AppendCustomerAndVehicle(sb, s, intake, openedDisplay, handover);
        AppendIntakeDetails(sb, s, intake, odometer, fuel);
        AppendPhotos(sb, s, intake.Workshop.TimeZone, photos);
    }

    private static void AppendCustomerAndVehicle(
        StringBuilder sb,
        DocumentStrings s,
        Domain.Documents.IntakeReceiptContentV1 intake,
        string openedDisplay,
        string handover)
    {
        sb.Append("<section class=\"sheet\"><div class=\"sheet-pad\"><div class=\"grid\"><div>");
        sb.Append(CultureInfo.InvariantCulture, $"<h2>{Enc(s.CustomerSection)}</h2>");
        AppendKv(sb, s.CustomerNameLabel, intake.CustomerName);
        AppendKv(sb, s.CustomerPhoneLabel, intake.CustomerPhone);
        AppendKv(sb, s.DateLabel, openedDisplay);
        sb.Append("</div><div>");
        sb.Append(CultureInfo.InvariantCulture, $"<h2>{Enc(s.VehicleSection)}</h2>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"kv\"><div class=\"kv-label\">{Enc(s.RegistrationLabel)}</div>");
        sb.Append(CultureInfo.InvariantCulture, $"<span class=\"plate\">{Enc(intake.VehicleRegistration)}</span></div>");
        AppendKv(sb, s.MakeModelLabel, intake.VehicleMakeModel ?? s.NotRecorded);
        AppendKv(sb, s.ExpectedHandoverLabel, handover);
        sb.Append("</div></div></div></section>");
    }

    private static void AppendIntakeDetails(
        StringBuilder sb,
        DocumentStrings s,
        Domain.Documents.IntakeReceiptContentV1 intake,
        string odometer,
        string fuel)
    {
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<section class=\"sheet\"><div class=\"sheet-head\"><h2>{Enc(s.IntakeSection)}</h2></div>");
        sb.Append("<div class=\"sheet-pad\"><div class=\"grid\">");
        AppendKv(sb, s.OdometerLabel, odometer);
        AppendKv(sb, s.FuelLevelLabel, fuel);
        sb.Append("</div><hr class=\"doc-divider\" />");
        AppendKv(sb, s.ComplaintLabel, intake.Complaint ?? s.NotRecorded);
        AppendKv(sb, s.RequestedWorkLabel, intake.RequestedWork ?? s.NotRecorded);
        AppendKv(sb, s.BelongingsLabel, intake.Belongings ?? s.NotRecorded);
        AppendKv(sb, s.ExistingDamageLabel, intake.ExistingDamage ?? s.NotRecorded);
        if (intake.RoughEstimatePaise is { } estimate)
        {
            AppendKv(sb, s.RoughEstimateLabel, WorkLocalizer.Money(estimate));
        }
        sb.Append("</div></section>");
    }

    private static void AppendPhotos(
        StringBuilder sb,
        DocumentStrings s,
        string timeZone,
        IReadOnlyList<DocumentPhotoLink> photos)
    {
        if (photos.Count == 0)
        {
            return;
        }

        sb.Append(
            CultureInfo.InvariantCulture,
            $"<section class=\"sheet\"><div class=\"sheet-head\"><h2>{Enc(s.PhotosSection)}</h2></div>");
        sb.Append("<div class=\"sheet-pad\"><div class=\"grid\">");
        foreach (var photo in photos)
        {
            var kind = DocumentLocalizer.PhotoKindLabel(s, photo.Kind);
            var taken = DocumentLocalizer.FormatWorkshopDateTime(photo.TakenAt, timeZone);
            sb.Append("<figure class=\"photo-card\">");
            sb.Append(CultureInfo.InvariantCulture, $"<img src=\"{Enc(photo.Url.ToString())}\" alt=\"{Enc(kind)}\" loading=\"lazy\" />");
            sb.Append(
                CultureInfo.InvariantCulture,
                $"<figcaption class=\"photo-cap\"><strong>{Enc(kind)}</strong><div class=\"muted\">{Enc(taken)}</div></figcaption>");
            sb.Append("</figure>");
        }

        sb.Append("</div></div></section>");
    }

    internal static void AppendKv(StringBuilder sb, string label, string value)
    {
        sb.Append("<div class=\"kv\">");
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"kv-label\">{Enc(label)}</div>");
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"kv-val\">{Enc(value)}</div>");
        sb.Append("</div>");
    }

    internal static string RenderNoticeBar(string text, string? secondary = null)
    {
        var label = secondary is null ? Enc(text) : $"{Enc(text)} · {Enc(secondary)}";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"<div class=\"notice-bar\" role=\"note\"><div class=\"notice-bar__inner\">{InfoIconSvg}<span>{label}</span></div></div>");
    }

    internal static string WrapPage(string language, string title, string bodyHtml, string? topNoticeHtml = null) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <!doctype html>
            <html lang="{Enc(language)}">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <meta name="robots" content="noindex, nofollow, noarchive" />
              <meta name="referrer" content="no-referrer" />
              <title>{Enc(title)}</title>
              <style>{SharedStyles}</style>
            </head>
            <body>{topNoticeHtml ?? string.Empty}{bodyHtml}</body>
            </html>
            """);

    internal static string Enc(string value) => WebUtility.HtmlEncode(value);

    private static string LoadSharedStyles()
    {
        using var stream = typeof(PublicDocumentHtmlRenderer).Assembly.GetManifestResourceStream(StylesResourceName)
            ?? throw new InvalidOperationException($"Missing embedded stylesheet '{StylesResourceName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
