using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Abstractions.Approvals;
using Wolverine;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>
/// Form posts to the approval page are refused when a browser made them from another site. The Origin must be the
/// configured public origin of the emailed links, or this request's own scheme and host; X-Forwarded-Host is ignored.
/// </summary>
public sealed class PublicApprovalOriginTests
{
    private const string PublicOrigin = "https://garage.sankrav.in";

    [Theory]
    [InlineData("https://garage.sankrav.in", false)]
    [InlineData("https://GARAGE.sankrav.in:443", false)]
    [InlineData("http://api.internal:8080", false)]
    [InlineData("http://garage.sankrav.in", true)]
    [InlineData("https://garage.sankrav.in:8443", true)]
    [InlineData("https://api.internal:8080", true)]
    [InlineData("https://evil.example", true)]
    [InlineData("null", true)]
    public void Origin_MustMatchThePublicOriginOrThisRequest_SchemeHostAndPort(string origin, bool refused)
    {
        var controller = Controller(origin);
        Assert.Equal(refused, controller.IsCrossSitePost());
    }

    [Fact]
    public void ForwardedHost_IsNotTrusted()
    {
        var controller = Controller("https://evil.example");
        controller.Request.Headers["X-Forwarded-Host"] = "evil.example";
        Assert.True(controller.IsCrossSitePost());
    }

    [Fact]
    public void SecFetchSite_DecidesWhenSent_AndNoHeadersAtAllIsNotABrowserPost()
    {
        var sameOrigin = Controller(null);
        sameOrigin.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        Assert.False(sameOrigin.IsCrossSitePost());

        var crossSite = Controller(PublicOrigin);
        crossSite.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.True(crossSite.IsCrossSitePost());

        Assert.False(Controller(null).IsCrossSitePost());
    }

    private static PublicApprovalsController Controller(string? origin)
    {
        var identity = Substitute.For<IApprovalIdentityPrimitives>();
        identity.PublicOrigin.Returns(PublicOrigin);
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("api.internal", 8080);
        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }

        return new PublicApprovalsController(Substitute.For<IMessageBus>(), Substitute.For<IApprovalPageRenderer>(), identity)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };
    }
}
