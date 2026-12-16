using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Unit.Tests;

public sealed class DomainEntityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Workshop_Create_WithValidInput_NormalizesAndAppliesDefaults()
    {
        var result = Workshop.Create(
            Guid.Empty,
            new WorkshopProfileInput("  Apex Motors  ", " +919876543210 ", " 42 Ring Road "),
            Now);

        Assert.False(result.IsError);
        var w = result.Value;
        Assert.NotEqual(Guid.Empty, w.Id);
        Assert.Equal("Apex Motors", w.Name);
        Assert.Equal("+919876543210", w.Phone);
        Assert.Equal("42 Ring Road", w.Address);
        Assert.Equal(Workshop.DefaultTimeZone, w.TimeZone);
        Assert.Equal(Workshop.DefaultDocumentLanguage, w.DocumentLanguage);
        Assert.Equal(Now, w.CreatedAt);
    }

    [Theory]
    [InlineData("", "123", "addr", "Workshop.InvalidName")]
    [InlineData("Name", " ", "addr", "Workshop.InvalidPhone")]
    [InlineData("Name", "123", "", "Workshop.InvalidAddress")]
    public void Workshop_Create_WithInvalidProfile_ReturnsValidationError(
        string name,
        string phone,
        string address,
        string expectedCode)
    {
        var result = Workshop.Create(Guid.NewGuid(), new WorkshopProfileInput(name, phone, address), Now);

        Assert.True(result.IsError);
        Assert.Equal(expectedCode, result.FirstError.Code);
    }

    [Fact]
    public void Workshop_UpdateProfile_UpdatesFieldsAndPreservesOptionalDefaults()
    {
        var workshop = Workshop.Create(
            Guid.NewGuid(),
            new WorkshopProfileInput("Old", "111", "Addr 1", "Asia/Kolkata", "hi-IN"),
            Now).Value;

        var later = Now.AddHours(2);
        var updated = workshop.UpdateProfile(new WorkshopProfileInput("New", "222", "Addr 2"), later);

        Assert.False(updated.IsError);
        Assert.Equal("New", workshop.Name);
        Assert.Equal("222", workshop.Phone);
        Assert.Equal("Addr 2", workshop.Address);
        Assert.Equal("Asia/Kolkata", workshop.TimeZone);
        Assert.Equal("hi-IN", workshop.DocumentLanguage);
        Assert.Equal(later, workshop.UpdatedAt);

        var invalid = workshop.UpdateProfile(new WorkshopProfileInput("", "222", "Addr 2"), later);
        Assert.True(invalid.IsError);
    }

    [Fact]
    public void StaffUser_Lifecycle_TracksVerificationPasswordAndDeactivation()
    {
        var user = StaffUser.CreateWithEmail("  Asha  ", "  Asha@Garage.IN ", "hash-1", false, Now, " 999 ");

        Assert.Equal("Asha", user.DisplayName);
        Assert.Equal("Asha@Garage.IN", user.Email);
        Assert.Equal("asha@garage.in", user.EmailNormalized);
        Assert.Equal("999", user.Phone);
        Assert.False(user.HasVerifiedContact);
        Assert.Equal(1, user.SecurityVersion);
        Assert.True(user.IsActive);

        var t1 = Now.AddMinutes(5);
        user.MarkEmailVerified(t1);
        Assert.True(user.EmailVerified);
        Assert.True(user.HasVerifiedContact);
        Assert.Equal(t1, user.UpdatedAt);

        user.MarkEmailVerified(t1.AddMinutes(1));
        Assert.Equal(t1, user.UpdatedAt);

        var t2 = Now.AddMinutes(10);
        user.UpdatePassword("hash-2", t2);
        Assert.Equal("hash-2", user.PasswordHash);
        Assert.Equal(2, user.SecurityVersion);

        user.IncrementSecurityVersion(t2.AddMinutes(1));
        Assert.Equal(3, user.SecurityVersion);

        user.Deactivate(t2.AddMinutes(2));
        Assert.False(user.IsActive);
        Assert.Equal(4, user.SecurityVersion);
    }

    [Fact]
    public void AuthVerificationCode_EnforcesExpiryAttemptsAndConsumption()
    {
        var code = AuthVerificationCode.Create(
            Guid.NewGuid(),
            VerificationPurpose.EmailVerification,
            "AABB",
            Now.AddMinutes(15),
            Now);

        Assert.True(code.IsUsable(Now.AddMinutes(1)));
        Assert.False(code.IsUsable(Now.AddMinutes(15)));

        for (var i = 0; i < AuthVerificationCode.MaxAttempts; i++)
        {
            code.RecordFailedAttempt();
        }

        Assert.False(code.IsUsable(Now.AddMinutes(1)));

        var fresh = AuthVerificationCode.Create(
            Guid.NewGuid(),
            VerificationPurpose.PasswordReset,
            "CCDD",
            Now.AddMinutes(15),
            Now);
        fresh.Consume(Now.AddMinutes(2));
        Assert.False(fresh.IsUsable(Now.AddMinutes(3)));
        Assert.Equal(Now.AddMinutes(2), fresh.ConsumedAt);
    }

    [Fact]
    public void WorkshopMember_ChangeRoleAndRemove_EnforcesActiveState()
    {
        var member = WorkshopMember.Create(Guid.NewGuid(), Guid.NewGuid(), WorkshopRole.Mechanic, Now);
        Assert.True(member.IsActive);

        var promoted = member.ChangeRole(WorkshopRole.Adviser, Now.AddMinutes(5));
        Assert.False(promoted.IsError);
        Assert.Equal(WorkshopRole.Adviser, member.Role);

        var removed = member.Remove(Now.AddMinutes(10));
        Assert.False(removed.IsError);
        Assert.False(member.IsActive);
        Assert.Equal(MembershipStatus.Removed, member.Status);
        Assert.Equal(Now.AddMinutes(10), member.RemovedAt);

        Assert.Equal(GarageErrors.Member.AlreadyRemoved, member.Remove(Now.AddMinutes(11)).FirstError);
        Assert.Equal(
            GarageErrors.Member.AlreadyRemoved,
            member.ChangeRole(WorkshopRole.Owner, Now.AddMinutes(12)).FirstError);
    }

    [Fact]
    public void StaffInvitation_AcceptAndRevoke_EnforceSingleUseAndExpiry()
    {
        var inv = StaffInvitation.Create(
            new InvitationCreateInput(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "  Ravi@Garage.IN ",
                WorkshopRole.Mechanic,
                "DEAD",
                Now.AddDays(7)),
            Now);

        Assert.Equal("ravi@garage.in", inv.EmailNormalized);
        Assert.True(inv.IsPending(Now.AddDays(1)));
        Assert.False(inv.IsPending(Now.AddDays(8)));

        var userId = Guid.NewGuid();
        Assert.False(inv.Accept(userId, Now.AddDays(1)).IsError);
        Assert.Equal(userId, inv.AcceptedByUserId);
        Assert.False(inv.IsPending(Now.AddDays(1)));
        Assert.Equal(GarageErrors.Invitation.InvalidOrExpired, inv.Accept(userId, Now.AddDays(2)).FirstError);

        var revocable = StaffInvitation.Create(
            new InvitationCreateInput(Guid.NewGuid(), Guid.NewGuid(), "a@b.com", WorkshopRole.Adviser, "BEEF", Now.AddDays(7)),
            Now);
        revocable.Revoke(Now.AddHours(1));
        Assert.False(revocable.IsPending(Now.AddHours(2)));
        Assert.Equal(GarageErrors.Invitation.InvalidOrExpired, revocable.Accept(userId, Now.AddHours(2)).FirstError);
    }

    [Fact]
    public void StaffSession_RotateAndRevoke_HandleFamilyScope()
    {
        var workshopA = Guid.NewGuid();
        var workshopB = Guid.NewGuid();
        var session = StaffSession.Create(
            new SessionCreateInput(Guid.NewGuid(), workshopA, 1, "HASH1", Now.AddDays(14)),
            Now);

        Assert.True(session.IsUsable(Now.AddDays(1)));
        Assert.Equal(session.Id, session.FamilyId);

        var sameWorkshopNext = session.Rotate(workshopA, 1, "HASH2", Now.AddDays(15), Now.AddHours(1));
        Assert.True(session.IsConsumed);
        Assert.False(session.IsUsable(Now.AddHours(2)));
        Assert.Equal(session.FamilyId, sameWorkshopNext.FamilyId);
        Assert.Equal(session.Id, sameWorkshopNext.ParentSessionId);

        var switchedWorkshopNext = sameWorkshopNext.Rotate(workshopB, 1, "HASH3", Now.AddDays(16), Now.AddHours(2));
        Assert.NotEqual(sameWorkshopNext.FamilyId, switchedWorkshopNext.FamilyId);
        Assert.Equal(workshopB, switchedWorkshopNext.WorkshopId);

        switchedWorkshopNext.Revoke("signed-out", Now.AddHours(3));
        Assert.True(switchedWorkshopNext.IsRevoked);
        Assert.False(switchedWorkshopNext.IsUsable(Now.AddHours(4)));
        switchedWorkshopNext.Revoke("second-reason", Now.AddHours(5));
        Assert.Equal("signed-out", switchedWorkshopNext.RevocationReason);
    }

    [Fact]
    public void GarageErrors_CatalogPropertiesReturnExpectedCodes()
    {
        Assert.Equal("Auth.InvalidCredentials", GarageErrors.Auth.InvalidCredentials.Code);
        Assert.Equal("Auth.EmailNotVerified", GarageErrors.Auth.EmailNotVerified.Code);
        Assert.Equal("Auth.InvalidVerificationCode", GarageErrors.Auth.InvalidVerificationCode.Code);
        Assert.Equal("Auth.InvalidRefreshToken", GarageErrors.Auth.InvalidRefreshToken.Code);
        Assert.Equal("Auth.AccountInactive", GarageErrors.Auth.AccountInactive.Code);
        Assert.Equal("Auth.Unauthorized", GarageErrors.Auth.Unauthorized.Code);
        Assert.Equal("Auth.Forbidden", GarageErrors.Auth.Forbidden.Code);
        Assert.Equal("Workshop.NotFound", GarageErrors.Workshop.NotFound.Code);
        Assert.Equal("Member.NotFound", GarageErrors.Member.NotFound.Code);
        Assert.Equal("Member.LastOwnerProtected", GarageErrors.Member.LastOwnerProtected.Code);
        Assert.Equal("Member.AlreadyActive", GarageErrors.Member.AlreadyActive.Code);
        Assert.Equal("Invitation.EmailMismatch", GarageErrors.Invitation.EmailMismatch.Code);
        Assert.Equal("Invitation.ContactRequired", GarageErrors.Invitation.ContactRequired.Code);
        Assert.Equal("Invitation.AccountRegistrationRequired", GarageErrors.Invitation.AccountRegistrationRequired.Code);
    }
}
