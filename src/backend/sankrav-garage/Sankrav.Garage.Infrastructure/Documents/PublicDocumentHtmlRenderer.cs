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
    private const string SharedStyles = """
        :root { color-scheme: light; }
        * { box-sizing: border-box; }
        body {
          margin: 0; padding: 16px; background: #f8fafc; color: #0f172a;
          font-family: system-ui, -apple-system, 'Noto Sans', sans-serif; line-height: 1.5;
        }
        .wrap { max-width: 680px; margin: 0 auto; }
        .card {
          background: #ffffff; border: 1px solid #cbd5e1; border-radius: 12px;
          padding: 20px; margin-bottom: 16px;
        }
        .banner {
          background: #fef3c7; border: 1px solid #f59e0b; color: #92400e;
          border-radius: 8px; padding: 10px 14px; font-weight: 600; text-align: center;
          margin-bottom: 16px;
        }
        .error {
          background: #fee2e2; border: 1px solid #ef4444; color: #991b1b;
          border-radius: 8px; padding: 10px 12px; margin-bottom: 14px; font-size: 0.95rem;
        }
        h1 { font-size: 1.35rem; margin: 0 0 8px; }
        h2 { font-size: 1.05rem; margin: 0 0 10px; color: #1e293b; }
        .muted { color: #475569; font-size: 0.92rem; }
        label { display: block; font-weight: 600; margin-bottom: 6px; }
        input[type="text"] {
          width: 100%; min-height: 48px; padding: 10px 12px; font-size: 1.15rem;
          letter-spacing: 0.08em; text-transform: uppercase;
          border: 1px solid #94a3b8; border-radius: 8px; margin-bottom: 14px;
        }
        input[type="tel"], input:not([type]), textarea {
          width: 100%; min-height: 48px; padding: 10px 12px; font-size: 1.05rem; font-family: inherit;
          border: 1px solid #94a3b8; border-radius: 8px; margin-bottom: 14px;
        }
        input[type="tel"] { letter-spacing: 0.08em; }
        textarea { min-height: 96px; resize: vertical; }
        .btn {
          display: inline-block; width: 100%; min-height: 48px; padding: 12px 16px;
          background: #0f172a; color: #ffffff; border: 0; border-radius: 8px;
          font-size: 1rem; font-weight: 600; text-align: center; text-decoration: none; cursor: pointer;
        }
        .grid { display: grid; grid-template-columns: 1fr; gap: 12px; }
        @media (min-width: 560px) { .grid { grid-template-columns: 1fr 1fr; } }
        .kv { margin-bottom: 8px; }
        .kv-label { font-size: 0.85rem; font-weight: 600; color: #475569; }
        .kv-val { white-space: pre-wrap; word-break: break-word; }
        .photo-card {
          border: 1px solid #e2e8f0; border-radius: 8px; overflow: hidden; background: #f8fafc;
        }
        .photo-card img { display: block; width: 100%; height: auto; max-height: 280px; object-fit: contain; }
        .photo-cap { padding: 8px 10px; font-size: 0.85rem; }
        """;

    public static string RenderUnavailable(string language)
    {
        var s = DocumentLocalizer.For(language);
        var body = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <main class="wrap">
              <section class="card">
                <h1>{Enc(s.LinkUnavailableTitle)}</h1>
                <p class="muted">{Enc(s.LinkUnavailableBody)}</p>
              </section>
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
        var body = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <main class="wrap">
              <section class="card">
                <h1>{Enc(s.CodePromptTitle)}</h1>
                <p class="muted">{Enc(s.CodePromptSubtitle)}: <strong>{Enc(maskedEmail)}</strong></p>
                {errorHtml}
                <form method="post" action="{Enc(action)}" autocomplete="off">
                  <label for="access-code">{Enc(s.CodeInputLabel)}</label>
                  <input id="access-code" name="code" type="text" inputmode="text"
                         placeholder="{Enc(s.CodeInputPlaceholder)}" maxlength="16" required />
                  <button class="btn" type="submit">{Enc(s.CodeSubmitButton)}</button>
                </form>
                <p class="muted" style="margin-top:14px">{Enc(s.CheckSpamHint)}</p>
                <p class="muted">{Enc(s.LostCodeHint)}</p>
              </section>
            </main>
            """);
        return WrapPage(s.Language, s.CodePromptTitle, body);
    }

    public static string RenderPdfNotReady(string rawToken, string language)
    {
        var s = DocumentLocalizer.For(language);
        var backUrl = $"/d/{Uri.EscapeDataString(rawToken)}";
        var body = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <main class="wrap">
              <section class="card">
                <h1>{Enc(s.ReceiptTitle)}</h1>
                <p class="muted">{Enc(s.PdfNotReady)}</p>
                <a class="btn" href="{Enc(backUrl)}">{Enc(s.CodeSubmitButton)}</a>
              </section>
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
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"banner\">{Enc(s.NotAnInvoice)}</div>");
        sb.Append("<section class=\"card\">");
        sb.Append(CultureInfo.InvariantCulture, $"<h1>{Enc(workshop.Name)}</h1>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"muted\">{Enc(workshop.Address)} · {Enc(workshop.Phone)}</div>");
        sb.Append("<hr style=\"border:0;border-top:1px solid #e2e8f0;margin:12px 0\" />");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div><strong>{Enc(title)}</strong> · {Enc(s.JobNumberLabel)} #{Enc(model.Content.JobNumber)}</div>");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"<div class=\"muted\">{Enc(s.VersionLabel)} {model.Version} · {Enc(createdDisplay)}</div>");
        if (pdfReady)
        {
            sb.Append(
                CultureInfo.InvariantCulture,
                $"<div style=\"margin-top:14px\"><a class=\"btn\" href=\"{Enc(pdfHref)}\">{Enc(s.DownloadPdf)}</a></div>");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\" style=\"margin-top:12px\">{Enc(s.PdfNotReady)}</p>");
        }

        sb.Append("</section>");
        if (model.Content.Intake is { } intake)
        {
            AppendIntake(sb, s, intake, photos);
        }
        else
        {
            PublicWorkHtml.AppendWorkDocument(sb, s, WorkLocalizer.For(model.Language), model.Content);
        }

        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\" style=\"text-align:center\">{Enc(s.NotAnInvoice)}</p>");
        sb.Append("</main>");
        return WrapPage(s.Language, $"{title} #{model.Content.JobNumber}", sb.ToString());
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
        sb.Append("<div class=\"grid\"><section class=\"card\">");
        sb.Append(CultureInfo.InvariantCulture, $"<h2>{Enc(s.CustomerSection)}</h2>");
        AppendKv(sb, s.CustomerNameLabel, intake.CustomerName);
        AppendKv(sb, s.CustomerPhoneLabel, intake.CustomerPhone);
        AppendKv(sb, s.DateLabel, openedDisplay);
        sb.Append("</section><section class=\"card\">");
        sb.Append(CultureInfo.InvariantCulture, $"<h2>{Enc(s.VehicleSection)}</h2>");
        AppendKv(sb, s.RegistrationLabel, intake.VehicleRegistration);
        AppendKv(sb, s.MakeModelLabel, intake.VehicleMakeModel ?? s.NotRecorded);
        AppendKv(sb, s.ExpectedHandoverLabel, handover);
        sb.Append("</section></div>");
    }

    private static void AppendIntakeDetails(
        StringBuilder sb,
        DocumentStrings s,
        Domain.Documents.IntakeReceiptContentV1 intake,
        string odometer,
        string fuel)
    {
        sb.Append("<section class=\"card\">");
        sb.Append(CultureInfo.InvariantCulture, $"<h2>{Enc(s.IntakeSection)}</h2>");
        sb.Append("<div class=\"grid\">");
        AppendKv(sb, s.OdometerLabel, odometer);
        AppendKv(sb, s.FuelLevelLabel, fuel);
        sb.Append("</div>");
        AppendKv(sb, s.ComplaintLabel, intake.Complaint ?? s.NotRecorded);
        AppendKv(sb, s.RequestedWorkLabel, intake.RequestedWork ?? s.NotRecorded);
        AppendKv(sb, s.BelongingsLabel, intake.Belongings ?? s.NotRecorded);
        AppendKv(sb, s.ExistingDamageLabel, intake.ExistingDamage ?? s.NotRecorded);
        sb.Append("</section>");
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

        sb.Append("<section class=\"card\">");
        sb.Append(CultureInfo.InvariantCulture, $"<h2>{Enc(s.PhotosSection)}</h2><div class=\"grid\">");
        foreach (var photo in photos)
        {
            var kind = DocumentLocalizer.PhotoKindLabel(s, photo.Kind);
            var taken = DocumentLocalizer.FormatWorkshopDateTime(photo.TakenAt, timeZone);
            sb.Append("<figure class=\"photo-card\" style=\"margin:0\">");
            sb.Append(CultureInfo.InvariantCulture, $"<img src=\"{Enc(photo.Url.ToString())}\" alt=\"{Enc(kind)}\" loading=\"lazy\" />");
            sb.Append(
                CultureInfo.InvariantCulture,
                $"<figcaption class=\"photo-cap\"><strong>{Enc(kind)}</strong><div class=\"muted\">{Enc(taken)}</div></figcaption>");
            sb.Append("</figure>");
        }

        sb.Append("</div></section>");
    }

    internal static void AppendKv(StringBuilder sb, string label, string value)
    {
        sb.Append("<div class=\"kv\">");
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"kv-label\">{Enc(label)}</div>");
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"kv-val\">{Enc(value)}</div>");
        sb.Append("</div>");
    }

    internal static string WrapPage(string language, string title, string bodyHtml) =>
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
            <body>{bodyHtml}</body>
            </html>
            """);

    internal static string Enc(string value) => WebUtility.HtmlEncode(value);
}
