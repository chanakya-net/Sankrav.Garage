using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Application.Features.Approvals;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Application.Features.Approvals.Handlers;
using Sankrav.Garage.Application.Features.Documents.Handlers;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>
/// The customer's approval page under <c>/a/{token}</c>. Plain HTML forms, no script, never cached, never indexed.
/// The viewing session cookie is HttpOnly, Secure, SameSite=Strict and limited to <c>/a/</c>. A browser carrying
/// the staff app's signed-in marker is refused: staff cannot answer for a customer. Form posts from another site
/// (by Sec-Fetch-Site or Origin) are refused before they reach the handler.
/// </summary>
[ApiController]
[Route("a")]
public sealed class PublicApprovalsController(
    IMessageBus bus,
    IApprovalPageRenderer renderer,
    IApprovalIdentityPrimitives identity) : ControllerBase
{
    public const string SessionCookieName = "sg_approval_session";
    public const string StaffMarkerCookieName = "sg_staff_signed_in";
    private const string HtmlContentType = "text/html; charset=utf-8";
    private const string CookiePath = "/a/";
    /// <summary>Room for many items with notes in Indian scripts, which take up to 9 bytes a letter once form-encoded.</summary>
    private const int MaxFormBytes = 64 * 1024;
    private const int MaxFormValueLength = 8 * 1024;

    [HttpGet("{token}")]
    [PublicEndpoint]
    [GarageRateLimit("public.approval.view", limit: 60, windowSeconds: 60, backoffSeconds: 60)]
    public async Task<IActionResult> View(string token, CancellationToken cancellationToken)
    {
        var response = await bus.InvokeAsync<PublicHtmlResponse>(new GetPublicApprovalPageQuery(Caller(token)), cancellationToken);
        return ToHtmlResult(response);
    }

    [HttpGet("{token}/request")]
    [PublicEndpoint]
    [GarageRateLimit("public.approval.view", limit: 60, windowSeconds: 60, backoffSeconds: 60)]
    public Task<IActionResult> ViewRequest(string token, CancellationToken cancellationToken) => View(token, cancellationToken);

    [HttpPost("{token}/verify")]
    [PublicEndpoint]
    [RequestSizeLimit(MaxFormBytes)]
    [GarageRateLimit("public.approval.verify", limit: 10, windowSeconds: 60, backoffSeconds: 300)]
    public async Task<IActionResult> Verify(string token, CancellationToken cancellationToken)
    {
        if (IsCrossSitePost())
        {
            return CrossSiteRefused();
        }

        var form = await ReadFormAsync(cancellationToken);
        var response = await bus.InvokeAsync<PublicHtmlResponse>(
            new VerifyApprovalIdentityCommand(
                Caller(token),
                form[ApprovalFormFields.JobNumber].ToString(),
                form[ApprovalFormFields.PhoneDigits].ToString()),
            cancellationToken);
        return ToHtmlResult(response);
    }

    [HttpPost("{token}/review")]
    [PublicEndpoint]
    [RequestSizeLimit(MaxFormBytes)]
    [GarageRateLimit("public.approval.review", limit: 30, windowSeconds: 60, backoffSeconds: 60)]
    public async Task<IActionResult> Review(string token, CancellationToken cancellationToken)
    {
        if (IsCrossSitePost())
        {
            return CrossSiteRefused();
        }

        var form = await ReadFormAsync(cancellationToken);
        var response = await bus.InvokeAsync<PublicHtmlResponse>(
            new ReviewApprovalDecisionCommand(
                Caller(token),
                Choices(form),
                form[ApprovalFormFields.Comment].ToString(),
                form[ApprovalFormFields.Edit] == "1"),
            cancellationToken);
        return ToHtmlResult(response);
    }

    [HttpPost("{token}/decision")]
    [PublicEndpoint]
    [RequestSizeLimit(MaxFormBytes)]
    [GarageRateLimit("public.approval.decide", limit: 10, windowSeconds: 60, backoffSeconds: 120)]
    public async Task<IActionResult> Decide(string token, CancellationToken cancellationToken)
    {
        if (IsCrossSitePost())
        {
            return CrossSiteRefused();
        }

        var form = await ReadFormAsync(cancellationToken);
        var response = await bus.InvokeAsync<PublicHtmlResponse>(
            new SubmitApprovalDecisionCommand(
                Caller(token),
                Choices(form),
                form[ApprovalFormFields.Comment].ToString(),
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString()),
            cancellationToken);
        return ToHtmlResult(response);
    }

    internal static IReadOnlyList<PublicItemChoice> Choices(IFormCollection form)
    {
        var choices = new List<PublicItemChoice>();
        foreach (var raw in form[ApprovalFormFields.Item].OfType<string>().Distinct(StringComparer.Ordinal).Take(200))
        {
            if (!Guid.TryParseExact(raw, "N", out var lineId))
            {
                continue;
            }

            var key = lineId.ToString("N");
            choices.Add(new PublicItemChoice(
                lineId,
                form[ApprovalFormFields.DecisionPrefix + key].ToString(),
                form[ApprovalFormFields.NotePrefix + key].ToString()));
        }

        return choices;
    }

    private PublicApprovalCaller Caller(string token)
    {
        var session = Request.Cookies.TryGetValue(SessionCookieName, out var cookie) ? cookie : null;
        return new PublicApprovalCaller(token, session, Request.Cookies.ContainsKey(StaffMarkerCookieName));
    }

    private async Task<IFormCollection> ReadFormAsync(CancellationToken cancellationToken)
    {
        if (!Request.HasFormContentType)
        {
            return FormCollection.Empty;
        }

        try
        {
            return await Request.ReadFormAsync(
                new FormOptions { ValueCountLimit = 700, ValueLengthLimit = MaxFormValueLength },
                cancellationToken);
        }
        catch (InvalidDataException)
        {
            return FormCollection.Empty;
        }
    }

    /// <summary>
    /// True for a post a browser made from another site. Sec-Fetch-Site is trusted when sent; otherwise a present
    /// Origin (scheme, host and port) must be the configured public origin the emailed links use, or this request's
    /// own scheme and host. X-Forwarded-Host is never trusted: anyone can send it. A client that sends neither header
    /// is not a browser acting for someone else, and the session cookie is SameSite=Strict anyway.
    /// </summary>
    internal bool IsCrossSitePost()
    {
        var fetchSite = Request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Length > 0)
        {
            return fetchSite is not ("same-origin" or "none");
        }

        var origin = Request.Headers.Origin.ToString();
        if (origin.Length == 0)
        {
            return false;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsed))
        {
            return true;
        }

        var originAuthority = parsed.GetLeftPart(UriPartial.Authority);
        var ownAuthority = $"{Request.Scheme}://{Request.Host.Value}";
        return !SameOrigin(originAuthority, identity.PublicOrigin) && !SameOrigin(originAuthority, ownAuthority);
    }

    private static bool SameOrigin(string origin, string expected) =>
        expected.Length > 0
        && Uri.TryCreate(expected, UriKind.Absolute, out var parsed)
        && string.Equals(origin, parsed.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    private ContentResult CrossSiteRefused() =>
        ToHtmlResult(new PublicHtmlResponse(
            StatusCodes.Status403Forbidden,
            renderer.Render(new ApprovalPageModel(ApprovalPageKind.Unavailable, string.Empty, DocumentLanguages.Default))));

    private ContentResult ToHtmlResult(PublicHtmlResponse response)
    {
        ApplyPublicHeaders();
        if (!string.IsNullOrEmpty(response.NewSessionToken))
        {
            Response.Cookies.Append(SessionCookieName, response.NewSessionToken, CookieOptions(response.NewSessionExpiresAt));
        }
        else if (response.ClearSessionCookie)
        {
            Response.Cookies.Delete(SessionCookieName, CookieOptions(null));
        }

        return new ContentResult { StatusCode = response.StatusCode, ContentType = HtmlContentType, Content = response.Html };
    }

    private void ApplyPublicHeaders()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy = new StringValues(
            "default-src 'none'; script-src 'none'; style-src 'unsafe-inline'; img-src 'self'; "
            + "form-action 'self'; frame-ancestors 'none'; base-uri 'none'");
    }

    private static CookieOptions CookieOptions(DateTimeOffset? expiresAt) =>
        new()
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            IsEssential = true,
            MaxAge = expiresAt is null ? null : TimeSpan.FromMinutes(30),
            Expires = expiresAt,
        };
}
