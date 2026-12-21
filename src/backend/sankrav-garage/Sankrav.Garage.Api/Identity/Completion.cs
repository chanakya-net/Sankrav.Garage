using Microsoft.Extensions.Options;
using Sankrav.Garage.Infrastructure.Identity;
using Sankrav.Identity.AspNetCore;
using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Api.Identity;

internal sealed class Completion(
    AccountCheck check, Admission admission, AppAttempts apps, AppCorrelation correlation,
    IInvitationClient invitations, IOptions<IdentityClientOptions> options)
    : IIdentityCompletion, IIdentityInvitationCompletion
{
    public async Task<IResult> CompleteAsync(HttpContext context, IdentityResult verified, string returnPage, CancellationToken ct)
    {
        var result = await check.CheckAsync(verified, ct);
        if (returnPage == "/app-return")
        {
            var handle = context.Request.Cookies[AppAttempts.Cookie];
            context.Response.Cookies.Delete(AppAttempts.Cookie, CookieOptions());
            return Reply(context, await apps.StageAsync(handle, correlation.Completed, result, ct));
        }

        return Reply(context, result.Refusal ?? await admission.AdmitAsync(result.Proof!, new Destination(returnPage), ct));
    }

    public async Task<IResult> CompleteInvitationAsync(
        HttpContext context, IdentityResult verified, InvitationHandoff handoff, CancellationToken ct)
    {
        var result = await check.CheckAsync(verified, ct);
        if (result.Refusal is not null)
        {
            return Reply(context, result.Refusal);
        }

        try
        {
            var request = new ResolveInvitation(handoff, verified.Sub, verified.Sid, verified.SecurityRevision);
            var evidence = await invitations.ResolveAsync(request, ct);
            if (evidence.Invitation != handoff.Invitation)
            {
                return Reply(context, Outcome.Denied);
            }

            return Reply(context, await admission.AdmitAsync(result.Proof!, new Destination("/join", Invite: evidence), ct));
        }
        catch (IdentityClientException ex) when (ex.StatusCode is 400 or 403 or 404 or 409 or 410)
        {
            return Reply(context, Outcome.Denied);
        }
    }

    internal static CookieOptions CookieOptions() => new()
    {
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Path = "/",
    };

    internal IResult Reply(HttpContext context, Outcome result)
    {
        IdentityMetrics.Outcomes.Add(1, new KeyValuePair<string, object?>("outcome", result.OutcomeName));
        return Results.Ok(new
        {
            outcome = result.OutcomeName,
            result.Session,
            result.ReturnPage,
            result.ReturnUrl,
            reference = context.TraceIdentifier,
            accountPortal = options.Value.Issuer,
        });
    }
}
