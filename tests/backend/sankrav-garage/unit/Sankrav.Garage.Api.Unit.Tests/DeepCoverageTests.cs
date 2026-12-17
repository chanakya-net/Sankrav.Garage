using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Api.RateLimiting;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.RateLimiting;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Approvals.Handlers;
using Sankrav.Garage.Application.Features.Approvals.Messages;
using Sankrav.Garage.Application.Features.Auth.Handlers;
using Sankrav.Garage.Application.Features.Workshops.Handlers;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Observability;
using Sankrav.Garage.Infrastructure.Persistence;
using Serilog.Events;
using Serilog.Parsing;
using Wolverine;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class DeepCoverageTests
{
    [Fact]
    public void Redactor_HandlesSequencesStructuresDictionariesDepthAndTruncation()
    {
        var redactor = new LogEventRedactor(maskPersonalData: true);
        var unmaskedPii = new LogEventRedactor(maskPersonalData: false);

        LogEventPropertyValue deep = new ScalarValue("leaf");
        for (var i = 0; i < 10; i++)
        {
            deep = new SequenceValue([deep]);
        }

        var dict = new DictionaryValue(
        [
            new KeyValuePair<ScalarValue, LogEventPropertyValue>(new ScalarValue("email"), new ScalarValue("a@b.com")),
            new KeyValuePair<ScalarValue, LogEventPropertyValue>(new ScalarValue("token"), new ScalarValue("secret")),
            new KeyValuePair<ScalarValue, LogEventPropertyValue>(new ScalarValue("safe"), new ScalarValue(new Uri("https://x.in?code=1234"))),
        ]);

        var structOk = new StructureValue(
            [new LogEventProperty("password", new ScalarValue("p")), new LogEventProperty("count", new ScalarValue(42))],
            "Payload");
        var structEx = new StructureValue([new LogEventProperty("Message", new ScalarValue("secret"))], "SqlException");
        var longString = new string('x', 5000);

        var ev = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Information,
            null,
            new MessageTemplateParser().Parse("Test {Deep} {Dict} {StructOk} {StructEx} {Long} {ExScalar}"),
            [
                new LogEventProperty("Deep", deep),
                new LogEventProperty("Dict", dict),
                new LogEventProperty("StructOk", structOk),
                new LogEventProperty("StructEx", structEx),
                new LogEventProperty("Long", new ScalarValue(longString)),
                new LogEventProperty("ExScalar", new ScalarValue(new InvalidOperationException("boom"))),
            ]);

        var redacted = redactor.Redact(ev);
        Assert.Equal(LogEventRedactor.MaskedSentinel, ((ScalarValue)redacted.Properties["StructEx"]).Value);
        Assert.Equal(LogEventRedactor.MaskedSentinel, ((ScalarValue)redacted.Properties["ExScalar"]).Value);
        var longVal = ((ScalarValue)redacted.Properties["Long"]).Value!.ToString();
        Assert.Contains(LogEventRedactor.TruncatedSentinel, longVal, StringComparison.Ordinal);

        Assert.Equal("user@domain.com", unmaskedPii.ScrubText("user@domain.com"));
        Assert.Equal(LogEventRedactor.MaskedSentinel, redactor.ScrubText("user@domain.com"));

        var disposed = false;
        using var innerSink = new DisposableSink(() => disposed = true);
        using (var wrapper = new RedactingSink(innerSink, redactor))
        {
            wrapper.Emit(ev);
        }

        Assert.True(disposed);
    }

    private sealed class DisposableSink(Action onDispose) : Serilog.Core.ILogEventSink, IDisposable
    {
        public void Emit(LogEvent logEvent) { }
        public void Dispose() => onDispose();
    }

    [Fact]
    public async Task RateLimitCleanupWorker_HandlesDeletionAndErrors()
    {
        var store = Substitute.For<IAtomicRateLimitStore>();
        store.DeleteExpiredAsync(Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(7);

        using var worker = new RateLimitCleanupWorker(store, TimeProvider.System, NullLogger<RateLimitCleanupWorker>.Instance);
        Assert.Equal(7, await worker.RunCleanupOnceAsync(CancellationToken.None));

        store.DeleteExpiredAsync(Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("db down"));
        Assert.Equal(0, await worker.RunCleanupOnceAsync(CancellationToken.None));
    }

    [Fact]
    public void SecretCarryingRecords_NeverPrintSecretsInToString()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.DoesNotContain("SEC", new RegisterRequest("A", "a@b.in", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new VerifyEmailRequest("a@b.in", "123456", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new EmailOnlyRequest("SEC@b.in").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new SignInRequest("a@b.in", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new RefreshRequest("SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new SignOutRequest("SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new ConfirmPasswordResetRequest("a@b.in", "123456", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new AcceptInvitationRequest("SEC", "A", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new RegisterCommand("A", "a@b.in", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new ResendVerificationCommand("SEC@b.in").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new VerifyEmailCommand("a@b.in", "123456", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new SignInCommand("a@b.in", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new RefreshSessionCommand("SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new SignOutCommand("SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new RequestPasswordResetCommand("SEC@b.in").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new ConfirmPasswordResetCommand("a@b.in", "123456", "SEC").ToString(), StringComparison.Ordinal);
        var invCmd = new InviteStaffCommand(Guid.NewGuid(), "SEC@b.in", WorkshopRole.Mechanic);
        Assert.DoesNotContain("SEC", invCmd.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new AcceptInvitationCommand("SEC", "A", "SEC").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new VerificationEmailMessage("a@b.in", "A", "SEC", now).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SEC", new PasswordResetEmailMessage("a@b.in", "A", "SEC", now).ToString(), StringComparison.Ordinal);
        var invMail = new StaffInvitationEmailMessage("a@b.in", "W", "O", WorkshopRole.Mechanic, "SEC", now);
        Assert.DoesNotContain("SEC", invMail.ToString(), StringComparison.Ordinal);
        var userDto = new StaffUserDto(Guid.NewGuid(), "A", "a@b.in", null, true);
        Assert.DoesNotContain(
            "SEC",
            new AuthSessionResponse("SEC", "SEC", now, now.AddDays(14), Guid.NewGuid(), userDto, null, []).ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Stage5SecretCarryingRecords_NeverPrintTheLinkTokenIdentityAnswersOrComments()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new ApprovalRequestEmailMessage("SEC@b.in", "W", "KL07", 1, "https://g.in/a/SEC", now, "Asia/Kolkata", "en-IN");
        var decision = new ApprovalDecisionEmailMessage("SEC@b.in", "W", "1042", 2, 1, 2, "SEC comment");
        var caller = new PublicApprovalCaller("SEC", "SEC", false);
        object[] records =
        [
            request,
            decision,
            caller,
            new DispatchApprovalRequestEmailMessage(Guid.NewGuid(), Guid.NewGuid(), "SEC", request),
            new DispatchApprovalDecisionEmailMessage(decision),
            new VerifyApprovalIdentityCommand(caller, "SEC", "SEC"),
            new SubmitApprovalDecisionCommand(caller, [], "SEC", "SEC", "SEC"),
            new ReviewApprovalDecisionCommand(caller, [], "SEC"),
            new ApprovalEmailContext(Guid.NewGuid(), Guid.NewGuid(), "SEC", "SEC@b.in", "W", "KL07", 1, now, "Asia/Kolkata", "en-IN"),
            new DecisionEmailContext("SEC@b.in", "W", "1042", 2, 1, 2, "SEC"),
            new PublicDecisionInput("SEC", "SEC", [], "SEC", "SEC", "SEC", now),
        ];
        Assert.All(records, r => Assert.DoesNotContain("SEC", r.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApprovalDispatch_RecordsSentOrFailed_ForTheLinkItWasQueuedWith()
    {
        var sender = Substitute.For<IAuthEmailSender>();
        var persistence = Substitute.For<IApprovalPersistence>();
        var retry = Substitute.For<IDocumentAccessCodePrimitives>();
        retry.EmailRetryDelays.Returns([]);
        var handler = new ApprovalDispatchHandler(
            sender,
            persistence,
            retry,
            Substitute.For<IMessageBus>(),
            TimeProvider.System,
            NullLogger<ApprovalDispatchHandler>.Instance);
        var (workshopId, requestId) = (Guid.NewGuid(), Guid.NewGuid());
        var email = new ApprovalRequestEmailMessage("c@b.in", "W", "KL07", 1, "https://g.in/a/t", DateTimeOffset.UtcNow, "Asia/Kolkata", "en-IN");
        var message = new DispatchApprovalRequestEmailMessage(workshopId, requestId, "hash-1", email);

        await handler.Handle(message, CancellationToken.None);
        await persistence.Received(1).RecordEmailResultAsync(
            workshopId, requestId, "hash-1", true, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());

        // With no retries left a failure is recorded, and a failure to record it is logged, never thrown.
        sender.SendApprovalRequestAsync(Arg.Any<ApprovalRequestEmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("smtp down"));
        persistence.RecordEmailResultAsync(
                Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), false, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("db down"));
        await handler.Handle(message, CancellationToken.None);
        await persistence.Received(1).RecordEmailResultAsync(
            workshopId, requestId, "hash-1", false, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());

        // A decision email that cannot be sent is only logged (it is a courtesy copy for staff).
        sender.SendApprovalDecisionAsync(Arg.Any<ApprovalDecisionEmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("smtp down"));
        await handler.Handle(
            new DispatchApprovalDecisionEmailMessage(new ApprovalDecisionEmailMessage("s@b.in", "W", "1042", 2, 1, 2, "ok")),
            CancellationToken.None);
    }

    [Fact]
    public void PersistenceFailures_And_DesignTimeFactory_HandleAllCases()
    {
        var serializationEx = new StubDbException("40001");
        Assert.Null(PersistenceFailures.GetRowConflict(new DbUpdateConcurrencyException("retry", serializationEx)));
        Assert.NotNull(PersistenceFailures.GetRowConflict(new DbUpdateConcurrencyException("conflict")));
        Assert.True(PersistenceFailures.IsUniqueViolation(new DbUpdateException("dup", new StubDbException("23505"))));
        Assert.True(PersistenceFailures.IsUniqueViolation(new StubDbException("23505")));
        Assert.True(PersistenceFailures.IsAbortedTransaction(new StubDbException("25P02")));
        Assert.False(PersistenceFailures.IsAbortedTransaction(new StubDbException("22000")));

        using var designContext = new DesignTimeGarageDbContextFactory().CreateDbContext([]);
        Assert.NotNull(designContext);
    }

    private sealed class StubDbException(string sqlState) : DbException
    {
        public override string? SqlState => sqlState;
    }
}
