using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Features.Documents.Handlers;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>
/// Public read-only customer document endpoints under <c>/d/{token}</c>.
/// Served outside the staff PWA and service worker, with strict no-store, no-referrer, noindex headers
/// and a link-bound HttpOnly/Secure/SameSite=Strict viewing session cookie.
/// </summary>
[ApiController]
[Route("d")]
public sealed class PublicDocumentsController(IMessageBus bus) : ControllerBase
{
    public const string SessionCookieName = "sg_doc_session";
    private const string HtmlContentType = "text/html; charset=utf-8";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [HttpGet("{token}")]
    [PublicEndpoint]
    [GarageRateLimit("public.document.view", limit: 60, windowSeconds: 60, backoffSeconds: 60)]
    public async Task<IActionResult> ViewLink(string token, CancellationToken cancellationToken)
    {
        var sessionToken = Request.Cookies.TryGetValue(SessionCookieName, out var cookie) ? cookie : null;
        var response = await bus.InvokeAsync<PublicHtmlResponse>(
            new GetPublicDocumentPageQuery(token, sessionToken),
            cancellationToken);
        return ToHtmlResult(token, response);
    }

    [HttpPost("{token}/open")]
    [PublicEndpoint]
    [RequestSizeLimit(4096)]
    [GarageRateLimit("public.document.open", limit: 20, windowSeconds: 60, backoffSeconds: 120)]
    public async Task<IActionResult> OpenWithCode(string token, CancellationToken cancellationToken)
    {
        var code = await ReadSubmittedCodeAsync(cancellationToken);
        var response = await bus.InvokeAsync<PublicHtmlResponse>(
            new OpenPublicDocumentCommand(token, code),
            cancellationToken);
        return ToHtmlResult(token, response);
    }

    [HttpGet("{token}/pdf")]
    [PublicEndpoint]
    [GarageRateLimit("public.document.pdf", limit: 30, windowSeconds: 60, backoffSeconds: 60)]
    public async Task<IActionResult> DownloadPdf(string token, CancellationToken cancellationToken)
    {
        var sessionToken = Request.Cookies.TryGetValue(SessionCookieName, out var cookie) ? cookie : null;
        var response = await bus.InvokeAsync<PublicPdfResponse>(
            new GetPublicDocumentPdfQuery(token, sessionToken),
            cancellationToken);

        ApplyPublicHeaders(allowedImageOrigins: null);
        if (response.ClearSessionCookie)
        {
            ClearSessionCookie(token);
        }

        if (response.StatusCode == StatusCodes.Status200OK && response.PdfBytes is not null)
        {
            return File(response.PdfBytes, "application/pdf", response.FileName ?? "document.pdf");
        }

        return new ContentResult
        {
            StatusCode = response.StatusCode,
            ContentType = HtmlContentType,
            Content = response.FallbackHtml ?? string.Empty,
        };
    }

    private ContentResult ToHtmlResult(string linkToken, PublicHtmlResponse response)
    {
        ApplyPublicHeaders(response.AllowedImageOrigins);
        if (!string.IsNullOrEmpty(response.NewSessionToken))
        {
            SetSessionCookie(linkToken, response.NewSessionToken, response.NewSessionExpiresAt);
        }
        else if (response.ClearSessionCookie)
        {
            ClearSessionCookie(linkToken);
        }

        return new ContentResult
        {
            StatusCode = response.StatusCode,
            ContentType = HtmlContentType,
            Content = response.Html,
        };
    }

    private void ApplyPublicHeaders(IReadOnlyList<string>? allowedImageOrigins)
    {
        var imgSrc = allowedImageOrigins is { Count: > 0 }
            ? $"'self' {string.Join(' ', allowedImageOrigins)}"
            : "'self'";
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'none'; style-src 'unsafe-inline'; img-src {imgSrc}; "
            + "form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
    }

    private static string CookiePathFor(string linkToken) =>
        string.IsNullOrWhiteSpace(linkToken) || linkToken.Length > 128
            ? "/d/"
            : $"/d/{Uri.EscapeDataString(linkToken.Trim())}";

    private void SetSessionCookie(string linkToken, string sessionToken, DateTimeOffset? expiresAt)
    {
        Response.Cookies.Append(
            SessionCookieName,
            sessionToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = CookiePathFor(linkToken),
                IsEssential = true,
                MaxAge = TimeSpan.FromMinutes(30),
                Expires = expiresAt,
            });
    }

    private void ClearSessionCookie(string linkToken)
    {
        Response.Cookies.Delete(
            SessionCookieName,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = CookiePathFor(linkToken),
                IsEssential = true,
            });
    }

    private async Task<string> ReadSubmittedCodeAsync(CancellationToken cancellationToken)
    {
        if (Request.HasFormContentType)
        {
            try
            {
                var form = await Request.ReadFormAsync(cancellationToken);
                return form["code"].ToString();
            }
            catch (InvalidDataException)
            {
                return string.Empty;
            }
        }

        if (Request.ContentType is not null
            && Request.ContentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var payload = await JsonSerializer.DeserializeAsync<OpenCodeJsonRequest>(
                    Request.Body,
                    JsonOptions,
                    cancellationToken);
                return payload?.Code ?? string.Empty;
            }
            catch (JsonException)
            {
                return string.Empty;
            }
        }

        return string.Empty;
    }

    private sealed record OpenCodeJsonRequest(string? Code);
}
