using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using ErrorOr;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Infrastructure.Observability;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class SafeErrorHandlingTests
{
    [Fact]
    public void SafeErrorFactory_MapsEveryKnownExceptionWithoutLeakingSecrets()
    {
        var factory = new SafeErrorFactory();

        var validationEx = new ValidationException(
        [
            new ValidationFailure("Password", "Invalid password SuperSecret1234", "SuperSecret1234"),
            new ValidationFailure("Email", "Email is required."),
        ]);
        var valErr = factory.Create(validationEx, "trace-1");
        Assert.Equal(400, valErr.Status);
        Assert.Equal("Validation.Failed", valErr.Code);
        Assert.NotNull(valErr.Errors);
        Assert.Equal("The value is not valid.", valErr.Errors![0].Description);
        Assert.DoesNotContain("SuperSecret1234", valErr.Errors[0].Description, StringComparison.Ordinal);
        Assert.Equal("Email is required.", valErr.Errors[1].Description);

        var badReq = factory.Create(new BadHttpRequestException("raw detail", 413), "trace-2");
        Assert.Equal(413, badReq.Status);
        Assert.Equal("Request.Invalid", badReq.Code);
        Assert.DoesNotContain("raw detail", badReq.Title, StringComparison.Ordinal);

        var argErr = factory.Create(new ArgumentException("sensitive arg detail"), "trace-3");
        Assert.Equal(400, argErr.Status);
        Assert.DoesNotContain("sensitive", argErr.Title, StringComparison.Ordinal);

        var concErr = factory.Create(new DbUpdateConcurrencyException("row version mismatch"), "trace-4");
        Assert.Equal(409, concErr.Status);
        Assert.Equal("Concurrency.Conflict", concErr.Code);

        var unauthErr = factory.Create(new UnauthorizedAccessException("token expired"), "trace-5");
        Assert.Equal(401, unauthErr.Status);

        var genericErr = factory.Create(new InvalidOperationException("connection string password=abc"), "trace-6");
        Assert.Equal(500, genericErr.Status);
        Assert.Equal("Internal.Unexpected", genericErr.Code);
        Assert.Equal("https://httpstatuses.com/500", genericErr.Type);
        Assert.DoesNotContain("password", genericErr.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void SafeTraceId_ValidatesAndFallsBackCleanly()
    {
        var ctx = new DefaultHttpContext { TraceIdentifier = "valid-trace_1:2.3" };
        Assert.Equal("valid-trace_1:2.3", SafeTraceId.Resolve(ctx));

        var badCtx = new DefaultHttpContext { TraceIdentifier = "bad trace\r\ninjection" };
        var resolved = SafeTraceId.Resolve(badCtx);
        Assert.NotEqual("bad trace\r\ninjection", resolved);
        Assert.Equal(resolved, badCtx.TraceIdentifier);

        using var activity = new Activity("test-op");
        activity.Start();
        Assert.Equal(activity.TraceId.ToHexString(), SafeTraceId.Resolve(new DefaultHttpContext()));
    }

    [Fact]
    public void SafeExceptionDescription_ExtractsTypesFramesAndStatusWithoutMessages()
    {
        var inner = new HttpRequestException("secret body", null, HttpStatusCode.BadGateway);
        Exception captured;
        try
        {
            throw new InvalidOperationException("secret outer message", inner);
        }
        catch (InvalidOperationException ex)
        {
            captured = ex;
        }

        var safe = SafeExceptionDescription.Describe(captured);
        Assert.Equal(2, safe.ExceptionTypes.Count);
        Assert.Equal(502, safe.ProviderStatus);
        Assert.NotEmpty(safe.ExceptionFrames);
        Assert.All(safe.ExceptionFrames, frame => Assert.DoesNotContain(".cs", frame, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExceptionHandlingMiddleware_WritesSafeProblemJsonAndHandlesDisconnect()
    {
        var diagnostics = new SafeDiagnosticWriter(NullLogger<SafeDiagnosticWriter>.Instance);
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new InvalidOperationException("SUPER_SECRET_DB_PASSWORD"),
            new SafeErrorFactory(),
            diagnostics);

        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(ctx);

        Assert.Equal(500, ctx.Response.StatusCode);
        Assert.Equal("application/problem+json", ctx.Response.ContentType);

        ctx.Response.Body.Position = 0;
        using var reader = new StreamReader(ctx.Response.Body);
        var body = await reader.ReadToEndAsync();
        Assert.DoesNotContain("SUPER_SECRET_DB_PASSWORD", body, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("Internal.Unexpected", json.RootElement.GetProperty("code").GetString());

        // Caller disconnect -> 499
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var disconnectCtx = new DefaultHttpContext { RequestAborted = cts.Token };
        var cancelMiddleware = new ExceptionHandlingMiddleware(
            _ => throw new OperationCanceledException(),
            new SafeErrorFactory(),
            diagnostics);
        await cancelMiddleware.InvokeAsync(disconnectCtx);
        Assert.Equal(499, disconnectCtx.Response.StatusCode);

        // 4xx rejection logs warning path
        var rejectMiddleware = new ExceptionHandlingMiddleware(
            _ => throw new UnauthorizedAccessException(),
            new SafeErrorFactory(),
            diagnostics);
        var rejectCtx = new DefaultHttpContext();
        rejectCtx.Response.Body = new MemoryStream();
        await rejectMiddleware.InvokeAsync(rejectCtx);
        Assert.Equal(401, rejectCtx.Response.StatusCode);
    }

    [Theory]
    [InlineData("55P03")]
    [InlineData("40P01")]
    [InlineData("40001")]
    public async Task LockContention_IsAConcurrencyConflict_LoggedAsRejectedNotUnexpected(string sqlState)
    {
        var factory = new SafeErrorFactory();
        foreach (var exception in new Exception[]
        {
            new StubDbException(sqlState),
            new DbUpdateException("save failed", new StubDbException(sqlState)),
            new DbUpdateConcurrencyException("retry", new StubDbException(sqlState)),
        })
        {
            var error = factory.Create(exception, "trace-lock");
            Assert.Equal(409, error.Status);
            Assert.Equal("Concurrency.Conflict", error.Code);
        }

        Assert.Equal(500, factory.Create(new StubDbException("22000"), "trace-other").Status);

        var diagnostics = Substitute.For<ISafeDiagnosticWriter>();
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new StubDbException(sqlState),
            factory,
            diagnostics);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(ctx);

        Assert.Equal(409, ctx.Response.StatusCode);
        diagnostics.Received(1).Rejected(Arg.Any<SafeDiagnosticContext>(), Arg.Any<Exception>());
        diagnostics.DidNotReceive().Unexpected(Arg.Any<SafeDiagnosticContext>(), Arg.Any<Exception>());
    }

    [Fact]
    public void ErrorOrActionResultExtensions_MapsAllStatusTypes()
    {
        var controller = new StubController { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

        Assert.IsType<NoContentResult>(ErrorOrFactory.From(Result.Success).ToActionResult(controller, 204));
        Assert.Equal(201, ((ObjectResult)ErrorOrFactory.From("ok").ToActionResult(controller, 201)).StatusCode);
        Assert.Equal(400, StatusOf(Error.Validation("V", "d"), controller));
        Assert.Equal(401, StatusOf(Error.Unauthorized("U", "d"), controller));
        Assert.Equal(403, StatusOf(Error.Forbidden("F", "d"), controller));
        Assert.Equal(404, StatusOf(Error.NotFound("N", "d"), controller));
        Assert.Equal(409, StatusOf(Error.Conflict("C", "d"), controller));
        Assert.Equal(500, StatusOf(Error.Failure("E", "d"), controller));
    }

    private static int? StatusOf(Error error, ControllerBase controller) =>
        ((ObjectResult)ErrorOrActionResultExtensions.ToProblemResult([error], controller)).StatusCode;

    private sealed class StubController : ControllerBase;

    private sealed class StubDbException(string sqlState) : DbException
    {
        public override string? SqlState => sqlState;
    }
}
