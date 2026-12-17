using System.Diagnostics;
using Microsoft.Extensions.Options;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Documents;
using Sankrav.Garage.Infrastructure.Notifications;
using Sankrav.Garage.Infrastructure.Observability;
using Serilog.Events;
using Serilog.Parsing;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class DocumentSecurityAndRenderingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 30, 0, TimeSpan.Zero);

    [Fact]
    public void AccessCodePrimitives_GeneratesUnambiguousCodesAndVerifiesCaseInsensitively()
    {
        var primitives = new DocumentAccessCodePrimitives(
            Options.Create(new DocumentOptions
            {
                AccessCodeHmacKey = "unit-test-hmac-secret-key-at-least-32-bytes-long!",
            }),
            Options.Create(new EmailOptions { PublicAppBaseUrl = "https://garage.sankrav.in" }));

        var linkId = Guid.NewGuid();
        var otherLinkId = Guid.NewGuid();
        var forbidden = new HashSet<char> { '0', 'O', '1', 'I', 'L' };

        for (var i = 0; i < 40; i++)
        {
            var generated = primitives.CreateAccessCode(linkId);
            Assert.Matches("^[2-9A-HJ-NP-Z]{4}-[2-9A-HJ-NP-Z]{4}$", generated.FormattedCode);
            Assert.DoesNotContain(generated.FormattedCode, ch => forbidden.Contains(ch));

            Assert.True(primitives.VerifyAccessCode(linkId, generated.HmacHashHex, generated.FormattedCode));
            var lowerNoDash = generated.FormattedCode.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
            Assert.True(primitives.VerifyAccessCode(linkId, generated.HmacHashHex, lowerNoDash));
            Assert.False(primitives.VerifyAccessCode(otherLinkId, generated.HmacHashHex, generated.FormattedCode));
            Assert.False(primitives.VerifyAccessCode(linkId, generated.HmacHashHex, "AAAA-BBBB"));
        }

        Assert.Equal("https://garage.sankrav.in/d/tok123", primitives.BuildPublicLinkUrl("tok123"));
    }

    [Theory]
    [InlineData("en-IN")]
    [InlineData("hi-IN")]
    [InlineData("ta-IN")]
    [InlineData("te-IN")]
    [InlineData("bn-IN")]
    [InlineData("ml-IN")]
    [InlineData("kn-IN")]
    [InlineData("mr-IN")]
    [InlineData("gu-IN")]
    public void QuestPdfRenderer_RendersValidPdfAndHtmlInEverySupportedLanguage(string language)
    {
        var renderer = new QuestPdfDocumentRenderer();
        var intake = new IntakeReceiptContentV1(
            new WorkshopReceiptSnapshot("Apex Motors · श्री मोटर", "+91 98470 00001", "12 MG Road, Kochi", "Asia/Kolkata"),
            "1042",
            Now,
            new DateOnly(2026, 12, 20),
            "Ravi Kumar",
            "+91 98470 12345",
            "KL 07 AB 1234",
            "Maruti Swift",
            42500,
            4,
            "Brake noise when stopping",
            "Inspect brake pads and discs",
            "Spare wheel and jack",
            "Light scratch on front bumper",
            []);
        var model = new DocumentRenderModel(
            Guid.NewGuid(),
            DocumentKind.Intake,
            1,
            IntakeReceiptContentV1.CurrentSchemaVersion,
            language,
            Now,
            intake);

        var pdf = renderer.RenderPdf(model, []);
        Assert.True(pdf.Length > 1000, $"Expected valid PDF bytes for {language}");
        Assert.Equal((byte)'%', pdf[0]);
        Assert.Equal((byte)'P', pdf[1]);
        Assert.Equal((byte)'D', pdf[2]);
        Assert.Equal((byte)'F', pdf[3]);

        // Selecting a non-English language renders a localized PDF distinct from the English default.
        if (!string.Equals(language, DocumentLanguages.Default, StringComparison.Ordinal))
        {
            var englishPdf = renderer.RenderPdf(model with { Language = DocumentLanguages.Default }, []);
            Assert.NotEqual(englishPdf.Length, pdf.Length);
        }

        var html = renderer.RenderPublicDocumentHtml("raw-token-value", model, [], pdfReady: true);
        var strings = DocumentLocalizer.For(language);
        Assert.Contains(strings.NotAnInvoice, html, StringComparison.Ordinal);
        Assert.Contains(strings.ReceiptTitle, html, StringComparison.Ordinal);
        Assert.Contains("KL 07 AB 1234", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactorAndSpanProcessor_MaskDocumentTokensCodesAndEmails()
    {
        var redactor = new LogEventRedactor(maskPersonalData: true);
        var template = new MessageTemplateParser().Parse("HTTP GET /d/SecretToken1234567890ABCDEF for {RecipientEmail} with {AccessCode}");
        var evt = new LogEvent(
            Now,
            LogEventLevel.Information,
            null,
            template,
            [
                new LogEventProperty("RecipientEmail", new ScalarValue("customer@example.com")),
                new LogEventProperty("AccessCode", new ScalarValue("K7MP-3XRT")),
                new LogEventProperty("RequestPath", new ScalarValue("/d/SecretToken1234567890ABCDEF/open")),
            ]);

        var redacted = redactor.Redact(evt);
        var rendered = redacted.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.DoesNotContain("SecretToken1234567890ABCDEF", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("customer@example.com", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("K7MP-3XRT", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretToken1234567890ABCDEF", redacted.Properties["RequestPath"].ToString(), StringComparison.Ordinal);

        using var activity = new Activity("GET /d/{token}");
        activity.SetTag("url.path", "/d/SecretToken1234567890ABCDEF/open");
        activity.SetTag("url.full", "https://garage.example/d/SecretToken1234567890ABCDEF?foo=bar");
        using var processor = new SafeSpanProcessor();
        processor.OnEnd(activity);

        Assert.DoesNotContain("SecretToken1234567890ABCDEF", activity.GetTagItem("url.path")?.ToString() ?? string.Empty);
        Assert.DoesNotContain("SecretToken1234567890ABCDEF", activity.GetTagItem("url.full")?.ToString() ?? string.Empty);
    }
}
