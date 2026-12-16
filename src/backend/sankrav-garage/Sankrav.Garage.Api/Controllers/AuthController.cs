using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(IMessageBus bus) : ControllerBase
{
    [HttpPost("register")]
    [PublicEndpoint]
    [GarageRateLimit(
        "auth.register",
        limit: 20,
        windowSeconds: 300,
        accountLimit: 5,
        accountWindowSeconds: 900,
        accountBackoffSeconds: 300)]
    public async Task<IActionResult> Register(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<GenericAuthAcceptedResponse>>(
            new RegisterCommand(request.DisplayName, request.Email, request.Phone),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("verify-email")]
    [PublicEndpoint]
    [GarageRateLimit(
        "auth.verify-email",
        limit: 25,
        windowSeconds: 300,
        backoffSeconds: 60,
        accountLimit: 5,
        accountWindowSeconds: 900,
        accountBackoffSeconds: 300)]
    public async Task<IActionResult> VerifyEmail(
        [FromBody] VerifyEmailRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<AuthSessionResponse>>(
            new VerifyEmailCommand(request.Email, request.Code, request.Password),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("resend-verification")]
    [PublicEndpoint]
    [GarageRateLimit(
        "auth.resend-verification",
        limit: 12,
        windowSeconds: 300,
        accountLimit: 3,
        accountWindowSeconds: 900,
        accountBackoffSeconds: 300)]
    public async Task<IActionResult> ResendVerification(
        [FromBody] EmailOnlyRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<GenericAuthAcceptedResponse>>(
            new ResendVerificationCommand(request.Email),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("sign-in")]
    [PublicEndpoint]
    [GarageRateLimit(
        "auth.sign-in",
        limit: 30,
        windowSeconds: 900,
        backoffSeconds: 60,
        accountLimit: 8,
        accountWindowSeconds: 900,
        accountBackoffSeconds: 300,
        accountPerNetwork: true)]
    public async Task<IActionResult> SignIn(
        [FromBody] SignInRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<AuthSessionResponse>>(
            new SignInCommand(request.Email, request.Password, request.WorkshopId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("refresh")]
    [PublicEndpoint]
    [GarageRateLimit("auth.refresh", limit: 30, windowSeconds: 300)]
    public async Task<IActionResult> Refresh(
        [FromBody] RefreshRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<AuthSessionResponse>>(
            new RefreshSessionCommand(request.RefreshToken, request.WorkshopId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("sign-out")]
    [PublicEndpoint]
    public async Task<IActionResult> SignOut(
        [FromBody] SignOutRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new SignOutCommand(request?.RefreshToken),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    [HttpPost("password-reset")]
    [PublicEndpoint]
    [GarageRateLimit(
        "auth.password-reset",
        limit: 12,
        windowSeconds: 300,
        accountLimit: 3,
        accountWindowSeconds: 3600,
        accountBackoffSeconds: 600)]
    public async Task<IActionResult> RequestPasswordReset(
        [FromBody] EmailOnlyRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<GenericAuthAcceptedResponse>>(
            new RequestPasswordResetCommand(request.Email),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("password-reset/confirm")]
    [PublicEndpoint]
    [GarageRateLimit(
        "auth.password-reset-confirm",
        limit: 20,
        windowSeconds: 300,
        backoffSeconds: 60,
        accountLimit: 5,
        accountWindowSeconds: 900,
        accountBackoffSeconds: 300)]
    public async Task<IActionResult> ConfirmPasswordReset(
        [FromBody] ConfirmPasswordResetRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new ConfirmPasswordResetCommand(request.Email, request.Code, request.NewPassword),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    [HttpGet("me")]
    [RequireSignedIn]
    public async Task<IActionResult> GetCurrentStaff(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<CurrentStaffResponse>>(
            new GetCurrentStaffQuery(),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

public sealed record RegisterRequest(string DisplayName, string Email, string? Phone = null)
    : IRateLimitAccountSubject
{
    public string? AccountKey => Email;
    public override string ToString() => nameof(RegisterRequest);
}

public sealed record VerifyEmailRequest(string Email, string Code, string Password) : IRateLimitAccountSubject
{
    public string? AccountKey => Email;
    public override string ToString() => nameof(VerifyEmailRequest);
}

public sealed record EmailOnlyRequest(string Email) : IRateLimitAccountSubject
{
    public string? AccountKey => Email;
    public override string ToString() => nameof(EmailOnlyRequest);
}

public sealed record SignInRequest(string Email, string Password, Guid? WorkshopId = null) : IRateLimitAccountSubject
{
    public string? AccountKey => Email;
    public override string ToString() => nameof(SignInRequest);
}

public sealed record RefreshRequest(string RefreshToken, Guid? WorkshopId = null)
{
    public override string ToString() => nameof(RefreshRequest);
}

public sealed record SignOutRequest(string? RefreshToken = null)
{
    public override string ToString() => nameof(SignOutRequest);
}

public sealed record ConfirmPasswordResetRequest(string Email, string Code, string NewPassword)
    : IRateLimitAccountSubject
{
    public string? AccountKey => Email;
    public override string ToString() => nameof(ConfirmPasswordResetRequest);
}
