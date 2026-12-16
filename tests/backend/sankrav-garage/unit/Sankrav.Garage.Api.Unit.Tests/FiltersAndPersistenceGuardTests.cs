using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Notifications;
using Sankrav.Garage.Infrastructure.Persistence;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class FiltersAndPersistenceGuardTests
{
    [Fact]
    public async Task RateLimitKeyHasher_And_ActionFilter_EnforceLimitsAndFailClosed()
    {
        var key1 = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var key2 = Convert.ToBase64String(Enumerable.Range(33, 32).Select(i => (byte)i).ToArray());
        var hasher = new RateLimitKeyHasher(Options.Create(new RateLimitOptions { BucketKey = key1, PreviousBucketKey = key2 }));
        Assert.Equal(2, hasher.HashKeys("ip:1.2.3.4").Count);
        Assert.Equal("10.0.0.1", RateLimitKeyHasher.NormalizeIp(IPAddress.Parse("::ffff:10.0.0.1")));
        Assert.Equal("2001:db8:1:200::", RateLimitKeyHasher.NormalizeIp(IPAddress.Parse("2001:db8:1:02ff:abcd:ef01:2345:6789")));

        var store = Substitute.For<IAtomicRateLimitStore>();
        var filter = new RateLimitActionFilter(
            store,
            hasher,
            Options.Create(new RateLimitOptions { Enabled = true, FailClosed = true }),
            TimeProvider.System);

        store.AcquireAsync(Arg.Any<IReadOnlyList<RateBudget>>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitResult(false, 10, 0, 45));
        var ctx429 = CreateActionContext(new GarageRateLimitAttribute("auth.sign-in", 10, 300));
        await filter.OnActionExecutionAsync(ctx429, () => throw new InvalidOperationException("should not run"));
        Assert.Equal(429, ((ObjectResult)ctx429.Result!).StatusCode);
        Assert.Equal("45", ctx429.HttpContext.Response.Headers.RetryAfter.ToString());

        store.AcquireAsync(Arg.Any<IReadOnlyList<RateBudget>>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new RateLimitStoreUnavailableException("down"));
        var ctx503 = CreateActionContext(new GarageRateLimitAttribute("auth.sign-in", 10, 300));
        await filter.OnActionExecutionAsync(ctx503, () => throw new InvalidOperationException("should not run"));
        Assert.Equal(503, ((ObjectResult)ctx503.Result!).StatusCode);
    }

    [Fact]
    public async Task GaragePermissionFilter_EnforcesDeclarationAuthWorkshopAndRole()
    {
        var staff = Substitute.For<ICurrentStaffContext>();
        var filter = new GaragePermissionFilter(staff);

        var undeclared = CreateAuthContext([]);
        await filter.OnAuthorizationAsync(undeclared);
        Assert.Equal(403, ((ObjectResult)undeclared.Result!).StatusCode);

        var pub = CreateAuthContext([new PublicEndpointAttribute()]);
        await filter.OnAuthorizationAsync(pub);
        Assert.Null(pub.Result);

        staff.IsAuthenticated.Returns(false);
        var unauth = CreateAuthContext([new RequireGaragePermissionAttribute(GarageAction.StaffManage)]);
        await filter.OnAuthorizationAsync(unauth);
        Assert.Equal(401, ((ObjectResult)unauth.Result!).StatusCode);

        var wsA = Guid.NewGuid();
        var wsB = Guid.NewGuid();
        staff.IsAuthenticated.Returns(true);
        staff.WorkshopId.Returns(wsA);
        staff.WorkshopRole.Returns(WorkshopRole.Owner);
        var wrongWs = CreateAuthContext([new RequireGaragePermissionAttribute(GarageAction.StaffManage)], wsB);
        await filter.OnAuthorizationAsync(wrongWs);
        Assert.Equal(403, ((ObjectResult)wrongWs.Result!).StatusCode);

        staff.WorkshopRole.Returns(WorkshopRole.Mechanic);
        var wrongRole = CreateAuthContext([new RequireGaragePermissionAttribute(GarageAction.StaffManage)], wsA);
        await filter.OnAuthorizationAsync(wrongRole);
        Assert.Equal(403, ((ObjectResult)wrongRole.Result!).StatusCode);

        staff.WorkshopRole.Returns(WorkshopRole.Owner);
        var ok = CreateAuthContext([new RequireGaragePermissionAttribute(GarageAction.StaffManage)], wsA);
        await filter.OnAuthorizationAsync(ok);
        Assert.Null(ok.Result);
    }

    [Fact]
    public async Task PersistenceAndMailGuards_ValidateEdgeCases()
    {
        var budgeted = Infrastructure.DependencyInjection.EnforcePoolBudget(
            "Host=localhost;Database=g;Maximum Pool Size=50");
        Assert.Contains("Maximum Pool Size=12", budgeted, StringComparison.Ordinal);

        var invalidLocks = new DatabaseLockOptions { Brief = TimeSpan.Zero, Standard = TimeSpan.FromMinutes(2) };
        Assert.Equal(2, invalidLocks.Validate().Count());

        using var cmdNoTx = new StubDbCommand($"-- {RowLockSqlTags.ForUpdate}\nSELECT 1");
        Assert.Throws<InvalidOperationException>(() =>
            RowLockCommandInterceptor.Instance.ReaderExecuting(cmdNoTx, default!, default));

        using var cmdAfterSql = new StubDbCommand($"SELECT 1;\n-- {RowLockSqlTags.ForUpdate}");
        Assert.Throws<InvalidOperationException>(() =>
            RowLockCommandInterceptor.Instance.ReaderExecuting(cmdAfterSql, default!, default));

        using var cmdNonSelect = new StubDbCommand($"-- {RowLockSqlTags.ForUpdate}\nDELETE FROM x", hasTransaction: true);
        Assert.Throws<InvalidOperationException>(() =>
            RowLockCommandInterceptor.Instance.ReaderExecuting(cmdNonSelect, default!, default));

        using var cmdValid = new StubDbCommand($"-- {RowLockSqlTags.ForUpdate}\nSELECT 1", hasTransaction: true);
        RowLockCommandInterceptor.Instance.ReaderExecuting(cmdValid, default!, default);
        Assert.EndsWith("FOR UPDATE", cmdValid.CommandText, StringComparison.Ordinal);

        var mail = new MailKitAuthEmailSender(
            Options.Create(new EmailOptions { Host = "" }),
            NullLogger<MailKitAuthEmailSender>.Instance);
        var now = DateTimeOffset.UtcNow;
        await mail.SendEmailVerificationAsync(
            new VerificationEmailMessage("a@b.com", "A", "123456", now),
            CancellationToken.None);
        await mail.SendPasswordResetAsync(
            new PasswordResetEmailMessage("a@b.com", "A", "123456", now),
            CancellationToken.None);
        await mail.SendStaffInvitationAsync(
            new StaffInvitationEmailMessage("a@b.com", "Apex", "Owner", WorkshopRole.Mechanic, "tok", now),
            CancellationToken.None);
    }

    private static ActionExecutingContext CreateActionContext(params object[] metadata)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        var descriptor = new ActionDescriptor { EndpointMetadata = [.. metadata] };
        var actionContext = new ActionContext(httpContext, new RouteData(), descriptor);
        return new ActionExecutingContext(actionContext, [], new Dictionary<string, object?>(), new object());
    }

    private static AuthorizationFilterContext CreateAuthContext(object[] metadata, Guid? routeWorkshopId = null)
    {
        var routeData = new RouteData();
        if (routeWorkshopId.HasValue)
        {
            routeData.Values["workshopId"] = routeWorkshopId.Value.ToString("D");
        }

        var descriptor = new ActionDescriptor { EndpointMetadata = [.. metadata] };
        return new AuthorizationFilterContext(new ActionContext(new DefaultHttpContext(), routeData, descriptor), []);
    }

    private sealed class StubDbCommand(string sql, bool hasTransaction = false) : DbCommand
    {
        private DbTransaction? _tx = hasTransaction ? Substitute.For<DbTransaction>() : null;

        [AllowNull]
        public override string CommandText { get; set; } = sql;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
        protected override DbTransaction? DbTransaction { get => _tx; set => _tx = value; }
        public override void Cancel() { }
        public override int ExecuteNonQuery() => 0;
        public override object? ExecuteScalar() => null;
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }
}
