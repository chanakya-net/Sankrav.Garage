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
            var generated = primitives.CreateAccessCodes(linkId).LongCode;
            Assert.Matches("^[2-9A-HJ-NP-Z]{4}-[2-9A-HJ-NP-Z]{4}$", generated.FormattedCode);
            Assert.DoesNotContain(generated.FormattedCode, ch => forbidden.Contains(ch));

            Assert.True(primitives.VerifyAccessCode(linkId, generated.HmacHashHex, generated.FormattedCode));
            var lowerNoDash = generated.FormattedCode.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
            Assert.True(primitives.VerifyAccessCode(linkId, generated.HmacHashHex, lowerNoDash));
            Assert.False(primitives.VerifyAccessCode(otherLinkId, generated.HmacHashHex, generated.FormattedCode));
            Assert.False(primitives.VerifyAccessCode(linkId, generated.HmacHashHex, "AAAA-BBBB"));
        }

        var message = primitives.CreateAccessCodes(linkId).ShortCode;
        Assert.Matches("^[0-9]{6}$", message.FormattedCode);
        Assert.True(primitives.VerifyAccessCode(linkId, message.HmacHashHex, message.FormattedCode));
        Assert.False(primitives.VerifyAccessCode(otherLinkId, message.HmacHashHex, message.FormattedCode));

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
            [],
            125_050);
        var model = new DocumentRenderModel(
            Guid.NewGuid(),
            DocumentKind.Intake,
            1,
            IntakeReceiptContentV1.CurrentSchemaVersion,
            language,
            Now,
            FrozenDocumentContent.ForIntake(intake));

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
        Assert.Contains(strings.RoughEstimateLabel, html, StringComparison.Ordinal);
        Assert.Contains("₹1,250.50", html, StringComparison.Ordinal);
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
    public void QuestPdfRenderer_RendersEstimateAndCompletionAsPdfAndHtml(string language)
    {
        var renderer = new QuestPdfDocumentRenderer();
        var work = WorkLocalizer.For(language);
        foreach (var (kind, content, expected) in new[]
        {
            (DocumentKind.Estimate, FrozenDocumentContent.ForEstimate(Estimate()), work.EstimateTitle),
            (DocumentKind.Completion, FrozenDocumentContent.ForCompletion(Completion("0.5 L of oil was not needed")), work.CompletionTitle),
        })
        {
            var model = new DocumentRenderModel(Guid.NewGuid(), kind, 2, 1, language, Now, content);
            var pdf = renderer.RenderPdf(model, []);
            Assert.True(pdf.Length > 1000, $"Expected PDF bytes for {kind} in {language}");
            Assert.Equal("%PDF"u8.ToArray(), pdf[..4]);

            var html = renderer.RenderPublicDocumentHtml("raw-token-value", model, [], pdfReady: true);
            Assert.Contains(expected, html, StringComparison.Ordinal);
            Assert.Contains("Engine oil", html, StringComparison.Ordinal);
            Assert.Contains(WorkLocalizer.Money(295_000), html, StringComparison.Ordinal);
            Assert.Contains(DocumentLocalizer.For(language).NotAnInvoice, html, StringComparison.Ordinal);
            if (kind == DocumentKind.Completion)
            {
                // The reason for the difference from the approved estimate is shown, under its localised label.
                Assert.Contains(work.DifferenceReasonLabel, html, StringComparison.Ordinal);
                Assert.Contains("0.5 L of oil was not needed", html, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void CompletionHtml_WithNoReasonBillOrLeftOutWork_HasNoEmptyCard()
    {
        var renderer = new QuestPdfDocumentRenderer();
        var model = new DocumentRenderModel(
            Guid.NewGuid(),
            DocumentKind.Completion,
            1,
            1,
            "en-IN",
            Now,
            FrozenDocumentContent.ForCompletion(Completion(null)));
        var html = renderer.RenderPublicDocumentHtml("raw-token-value", model, [], pdfReady: true);
        Assert.DoesNotContain("<section class=\"card\"></section>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactorAndSpanProcessor_MaskApprovalLinksIdentityAnswersAndCustomerText()
    {
        var redactor = new LogEventRedactor(maskPersonalData: true);
        var template = new MessageTemplateParser().Parse("HTTP POST /a/ApprovalToken1234567890ABCDEF/decision {Comment}");
        string[] names = ["PhoneDigits", "JobNumber", "Comment", "CustomerComment", "Note", "CustomerNote", "EvidenceNote"];
        var evt = new LogEvent(
            Now,
            LogEventLevel.Information,
            null,
            template,
            names.Select(n => new LogEventProperty(n, new ScalarValue("SECRET-" + n))));

        var redacted = redactor.Redact(evt);
        var rendered = redacted.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.DoesNotContain("ApprovalToken1234567890ABCDEF", rendered, StringComparison.Ordinal);
        foreach (var name in names)
        {
            Assert.Equal($"\"{LogEventRedactor.MaskedSentinel}\"", redacted.Properties[name].ToString());
        }

        // The identity answers are masked even where personal data is otherwise allowed through.
        var lenient = new LogEventRedactor(maskPersonalData: false).Redact(evt);
        Assert.DoesNotContain("SECRET-PhoneDigits", lenient.Properties["PhoneDigits"].ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-JobNumber", lenient.Properties["JobNumber"].ToString(), StringComparison.Ordinal);

        using var activity = new Activity("POST /a/{token}/decision");
        activity.SetTag("url.path", "/a/ApprovalToken1234567890ABCDEF/decision");
        using var processor = new SafeSpanProcessor();
        processor.OnEnd(activity);
        Assert.DoesNotContain("ApprovalToken1234567890ABCDEF", activity.GetTagItem("url.path")?.ToString() ?? string.Empty);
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

    private static WorkshopReceiptSnapshot Workshop() => new("Apex Motors", "+91 98470 00001", "12 MG Road, Kochi", "Asia/Kolkata");

    private static EstimateContentV1 Estimate()
    {
        EstimateLineSnapshot Line(string description, string quantity, long rate, long total, LineApprovalStatus status) =>
            new(
                Guid.NewGuid(),
                JobLineKind.Part,
                description,
                "L",
                quantity,
                rate,
                total,
                "Due",
                "Engine wear",
                true,
                status,
                EstimateLineChange.New);
        return new EstimateContentV1(
            Workshop(),
            "1042",
            Now,
            "Ravi Kumar",
            "KL 07 AB 1234",
            "Maruti Swift",
            1,
            290_000,
            [
                Line("Engine oil", "4", 60_000, 240_000, LineApprovalStatus.Covered),
                Line("Oil filter", "1", 55_000, 55_000, LineApprovalStatus.NeedsApproval),
            ],
            [],
            295_000,
            240_000,
            55_000);
    }

    private static CompletionContentV1 Completion(string? reason) =>
        new(
            Workshop(),
            "1042",
            Now,
            "Ravi Kumar",
            "KL 07 AB 1234",
            "Maruti Swift",
            [new CompletionLineSnapshot(Guid.NewGuid(), JobLineKind.Part, "Engine oil", "L", "4", "3.5", 60_000, 210_000)],
            [],
            [],
            295_000,
            325_000,
            -30_000,
            reason,
            null,
            Now);
}
