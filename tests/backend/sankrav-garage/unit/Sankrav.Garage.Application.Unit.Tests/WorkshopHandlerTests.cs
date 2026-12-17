using ErrorOr;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Application.Features.Auth.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Abstractions;
using Sankrav.Garage.Application.Features.Workshops.Contracts;
using Sankrav.Garage.Application.Features.Workshops.Handlers;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class WorkshopHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 11, 0, 0, TimeSpan.Zero);
    private readonly IWorkshopPersistence _persistence = Substitute.For<IWorkshopPersistence>();
    private readonly ICurrentStaffContext _currentStaff = Substitute.For<ICurrentStaffContext>();
    private readonly IPasswordHashing _hashing = Substitute.For<IPasswordHashing>();
    private readonly IOpaqueTokenPrimitives _tokens = Substitute.For<IOpaqueTokenPrimitives>();
    private readonly IAccessTokenIssuer _issuer = Substitute.For<IAccessTokenIssuer>();
    private readonly IAuthEmailSender _emailSender = Substitute.For<IAuthEmailSender>();
    private readonly TimeProvider _time = CreateFixedTime(Now);

    public WorkshopHandlerTests()
    {
        _currentStaff.IsAuthenticated.Returns(true);
        _currentStaff.StaffUserId.Returns(Guid.NewGuid());
        _hashing.Hash(Arg.Any<string>()).Returns("bcrypt-hash");
        _tokens.CreateToken().Returns(new OpaqueToken("plain-tok", "TOK_HASH"));
        _tokens.HashToken(Arg.Any<string>()).Returns("TOK_HASH");
        _issuer.Issue(Arg.Any<AccessTokenInput>(), Arg.Any<DateTimeOffset>())
            .Returns(new IssuedAccessToken("jwt-token", Now.AddMinutes(15)));
    }

    [Fact]
    public async Task CreateWorkshop_ReturnsWorkshopAndScopedSession()
    {
        var user = StaffUser.CreateWithEmail("Asha", "asha@garage.in", "h", true, Now);
        var workshop = Workshop.Create(Guid.NewGuid(), new WorkshopProfileInput("Apex", "999", "Road 1"), Now).Value;
        var summary = new WorkshopSummaryDto(workshop.Id, workshop.Name, WorkshopRole.Owner, Guid.NewGuid());
        var session = StaffSession.Create(new SessionCreateInput(user.Id, workshop.Id, 1, "TOK_HASH", Now.AddDays(14)), Now);

        _persistence.CreateWorkshopWithOwnerAsync(Arg.Any<CreateWorkshopPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(new CreateWorkshopPersistenceResult(workshop, new SessionIssueResult(user, session, summary, [summary])));

        var createHandler = new CreateWorkshopCommandHandler(_persistence, _currentStaff, _tokens, _issuer, _time);
        var created = await createHandler.Handle(new CreateWorkshopCommand("Apex", "999", "Road 1"), CancellationToken.None);
        Assert.False(created.IsError);
        Assert.False(created.Value.Replayed);
        Assert.Equal("Apex", created.Value.Response.Workshop.Name);
        Assert.Equal("jwt-token", created.Value.Response.Session.AccessToken);

        // Without a key the persistence layer gets none (the old, unkeyed behaviour).
        await _persistence.Received(1).CreateWorkshopWithOwnerAsync(
            Arg.Is<CreateWorkshopPersistenceInput>(i => i.RequestKey == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateWorkshop_WithKey_PassesKeyAndFingerprint_AndReportsReplay()
    {
        var user = StaffUser.CreateWithEmail("Asha", "asha@garage.in", "h", true, Now);
        var workshop = Workshop.Create(Guid.NewGuid(), new WorkshopProfileInput("Apex", "999", "Road 1"), Now).Value;
        var summary = new WorkshopSummaryDto(workshop.Id, workshop.Name, WorkshopRole.Owner, Guid.NewGuid());
        var session = StaffSession.Create(new SessionCreateInput(user.Id, workshop.Id, 1, "TOK_HASH", Now.AddDays(14)), Now);
        CreateWorkshopPersistenceInput? sent = null;
        _persistence.CreateWorkshopWithOwnerAsync(Arg.Do<CreateWorkshopPersistenceInput>(i => sent = i), Arg.Any<CancellationToken>())
            .Returns(new CreateWorkshopPersistenceResult(
                workshop,
                new SessionIssueResult(user, session, summary, [summary]),
                Replayed: true));

        var key = Guid.NewGuid();
        var handler = new CreateWorkshopCommandHandler(_persistence, _currentStaff, _tokens, _issuer, _time);
        var result = await handler.Handle(new CreateWorkshopCommand("Apex", "999", "Road 1") { RequestKey = key }, CancellationToken.None);

        Assert.True(result.Value.Replayed);
        Assert.Equal(key, sent!.RequestKey!.Key);
        Assert.Equal(workshop.Id, result.Value.Response.Workshop.Id);

        // A replay still gets the session made for this request, never a stored one.
        Assert.Equal("TOK_HASH", sent.RefreshTokenHash);
        Assert.Equal("plain-tok", result.Value.Response.Session.RefreshToken);
    }

    [Fact]
    public void WorkshopFingerprint_IgnoresSpacingAndDefaults_ButNotContent()
    {
        static string Fingerprint(WorkshopProfileInput input) =>
            CreateWorkshopCommandHandler.ToRequestKey(Guid.NewGuid(), Workshop.Create(Guid.NewGuid(), input, Now).Value)!.Fingerprint;

        var plain = Fingerprint(new WorkshopProfileInput("Apex", "999", "Road 1"));
        Assert.Equal(plain, Fingerprint(new WorkshopProfileInput(" Apex ", "999 ", " Road 1")));
        Assert.Equal(plain, Fingerprint(new WorkshopProfileInput("Apex", "999", "Road 1", Workshop.DefaultTimeZone)));
        Assert.NotEqual(plain, Fingerprint(new WorkshopProfileInput("Apex", "998", "Road 1")));
        Assert.NotEqual(plain, Fingerprint(new WorkshopProfileInput("Apex", "999", "Road 1", JobAgeingDays: 9)));
        var unkeyed = Workshop.Create(Guid.NewGuid(), new WorkshopProfileInput("A", "1", "R"), Now).Value;
        Assert.Null(CreateWorkshopCommandHandler.ToRequestKey(null, unkeyed));
    }

    [Fact]
    public async Task GetAndUpdateWorkshop_HandleFoundAndNotFound()
    {
        var workshop = Workshop.Create(Guid.NewGuid(), new WorkshopProfileInput("Apex", "999", "Road 1"), Now).Value;
        _persistence.GetWorkshopAsync(workshop.Id, Arg.Any<CancellationToken>()).Returns(workshop);
        var getHandler = new GetWorkshopQueryHandler(_persistence);
        Assert.Equal("Apex", (await getHandler.Handle(new GetWorkshopQuery(workshop.Id), CancellationToken.None)).Value.Name);

        _persistence.GetWorkshopAsync(Arg.Is<Guid>(id => id != workshop.Id), Arg.Any<CancellationToken>())
            .Returns((Workshop?)null);
        Assert.Equal(
            GarageErrors.Workshop.NotFound,
            (await getHandler.Handle(new GetWorkshopQuery(Guid.NewGuid()), CancellationToken.None)).FirstError);

        _persistence.UpdateWorkshopAsync(workshop.Id, Arg.Any<WorkshopProfileInput>(), Now, Arg.Any<CancellationToken>())
            .Returns(workshop);
        var updateHandler = new UpdateWorkshopCommandHandler(_persistence, _time);
        var updated = await updateHandler.Handle(
            new UpdateWorkshopCommand(workshop.Id, "Apex", "999", "Road 1"),
            CancellationToken.None);
        Assert.False(updated.IsError);
    }

    [Fact]
    public async Task InviteAndListInvitations_TolerateMailOutage()
    {
        var wsId = Guid.NewGuid();
        var inv = StaffInvitation.Create(
            new InvitationCreateInput(wsId, Guid.NewGuid(), "ravi@garage.in", WorkshopRole.Mechanic, "TOK_HASH", Now.AddDays(7)),
            Now);

        _persistence.CreateInvitationAsync(Arg.Any<CreateInvitationPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(new CreatedInvitationResult(inv, "Apex", "Asha"));
        _emailSender.SendStaffInvitationAsync(Arg.Any<StaffInvitationEmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var inviteHandler = new InviteStaffCommandHandler(
            _persistence, _currentStaff, _tokens, _emailSender, _time, NullLogger<InviteStaffCommandHandler>.Instance);
        var invited = await inviteHandler.Handle(
            new InviteStaffCommand(wsId, "ravi@garage.in", WorkshopRole.Mechanic),
            CancellationToken.None);
        Assert.False(invited.IsError);
        Assert.Equal(WorkshopRole.Mechanic, invited.Value.Role);

        _persistence.ListInvitationsAsync(wsId, Arg.Any<CancellationToken>()).Returns([invited.Value]);
        var listInv = await new ListInvitationsQueryHandler(_persistence)
            .Handle(new ListInvitationsQuery(wsId), CancellationToken.None);
        Assert.Single(listInv.Value);
    }

    [Fact]
    public async Task AcceptInvitationAndManageMembers_DelegateCleanly()
    {
        var wsId = Guid.NewGuid();
        var user = StaffUser.CreateWithEmail("Ravi", "ravi@garage.in", "h", true, Now);
        var summary = new WorkshopSummaryDto(wsId, "Apex", WorkshopRole.Mechanic, Guid.NewGuid());
        var session = StaffSession.Create(new SessionCreateInput(user.Id, wsId, 1, "TOK_HASH", Now.AddDays(14)), Now);
        _persistence.AcceptInvitationAsync(Arg.Any<AcceptInvitationPersistenceInput>(), Arg.Any<CancellationToken>())
            .Returns(new SessionIssueResult(user, session, summary, [summary]));

        var acceptHandler = new AcceptInvitationCommandHandler(_persistence, _currentStaff, _hashing, _tokens, _issuer, _time);
        var accepted = await acceptHandler.Handle(
            new AcceptInvitationCommand("raw-invite", "Ravi", "StrongPass123!"),
            CancellationToken.None);
        Assert.False(accepted.IsError);
        Assert.Equal(WorkshopRole.Mechanic, accepted.Value.ActiveWorkshop?.Role);

        var memberDto = new WorkshopMemberDto(
            summary.MemberId, user.Id, "Ravi", "ravi@garage.in", null, WorkshopRole.Adviser, MembershipStatus.Active, Now, null);
        _persistence.ListMembersAsync(wsId, Arg.Any<CancellationToken>()).Returns([memberDto]);
        var members = await new ListMembersQueryHandler(_persistence).Handle(new ListMembersQuery(wsId), CancellationToken.None);
        Assert.Single(members.Value);

        _persistence.ChangeMemberRoleAsync(
                wsId,
                _currentStaff.StaffUserId,
                summary.MemberId,
                WorkshopRole.Adviser,
                Now,
                Arg.Any<CancellationToken>())
            .Returns(memberDto);
        var changed = await new ChangeMemberRoleCommandHandler(_persistence, _currentStaff, _time)
            .Handle(new ChangeMemberRoleCommand(wsId, summary.MemberId, WorkshopRole.Adviser), CancellationToken.None);
        Assert.Equal(WorkshopRole.Adviser, changed.Value.Role);

        _persistence.RemoveMemberAsync(wsId, _currentStaff.StaffUserId, summary.MemberId, Now, Arg.Any<CancellationToken>())
            .Returns(Result.Success);
        var removed = await new RemoveMemberCommandHandler(_persistence, _currentStaff, _time)
            .Handle(new RemoveMemberCommand(wsId, summary.MemberId), CancellationToken.None);
        Assert.False(removed.IsError);
    }

    [Fact]
    public void WorkshopValidators_RejectInvalidPayloads()
    {
        Assert.False(new CreateWorkshopCommandValidator().Validate(new CreateWorkshopCommand("", "", "")).IsValid);
        Assert.False(new CreateWorkshopCommandValidator()
            .Validate(new CreateWorkshopCommand("Apex", "999", "Road 1") { RequestKey = Guid.Empty }).IsValid);
        Assert.True(new CreateWorkshopCommandValidator()
            .Validate(new CreateWorkshopCommand("Apex", "999", "Road 1") { RequestKey = Guid.NewGuid() }).IsValid);
        Assert.False(new UpdateWorkshopCommandValidator().Validate(new UpdateWorkshopCommand(Guid.Empty, "", "", "")).IsValid);
        Assert.False(new InviteStaffCommandValidator().Validate(new InviteStaffCommand(Guid.Empty, "bad", (WorkshopRole)99)).IsValid);
        Assert.False(new AcceptInvitationCommandValidator().Validate(new AcceptInvitationCommand("", null, "123")).IsValid);
        Assert.False(new ChangeMemberRoleCommandValidator()
            .Validate(new ChangeMemberRoleCommand(Guid.Empty, Guid.Empty, (WorkshopRole)99)).IsValid);
        Assert.False(new RemoveMemberCommandValidator().Validate(new RemoveMemberCommand(Guid.Empty, Guid.Empty)).IsValid);
    }

    private static TimeProvider CreateFixedTime(DateTimeOffset utcNow)
    {
        var provider = Substitute.For<TimeProvider>();
        provider.GetUtcNow().Returns(utcNow);
        return provider;
    }
}
