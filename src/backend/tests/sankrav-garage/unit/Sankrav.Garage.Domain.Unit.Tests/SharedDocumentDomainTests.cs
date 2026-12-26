using System.Text.Json;
using Sankrav.Garage.Domain.Common;
using Sankrav.Garage.Domain.Documents;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Unit.Tests;

public sealed class SharedDocumentDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IntakeReceiptContentV1_AllowlistMatchesExactDeclaredProperties()
    {
        // Fails if anyone adds a field to the customer document snapshot without explicitly listing it here.
        var receiptProps = typeof(IntakeReceiptContentV1).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();
        string[] allowedReceiptProps =
        [
            "Belongings",
            "Complaint",
            "CustomerName",
            "CustomerPhone",
            "ExistingDamage",
            "ExpectedHandover",
            "FuelLevel",
            "JobNumber",
            "JobOpenedAt",
            "OdometerKm",
            "Photos",
            "RequestedWork",
            "RoughEstimatePaise",
            "VehicleMakeModel",
            "VehicleRegistration",
            "Workshop",
        ];
        Assert.Equal(allowedReceiptProps, receiptProps);

        var workshopProps = typeof(WorkshopReceiptSnapshot).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(["Address", "Name", "Phone", "TimeZone"], workshopProps);

        var photoProps = typeof(DocumentPhotoSnapshot).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(["Height", "Kind", "SourcePhotoId", "TakenAt", "Width"], photoProps);
    }

    [Fact]
    public void IntakeReceiptBuilder_ExcludesCustomerEmailInternalNotesUnchosenPhotosAndGps()
    {
        var workshop = Workshop.Create(
            Guid.NewGuid(),
            new WorkshopProfileInput("Apex Garage", "+91 98470 00001", "12 MG Road, Kochi"),
            Now).Value;
        var customer = Customer.Create(workshop.Id, "Ravi Kumar", "+91 98470 12345", Now, "ravi.secret@gmail.com").Value;
        var vehicle = Vehicle.Create(workshop.Id, customer.Id, "KL07AB1234", "Maruti Swift", Now).Value;
        var opened = Job.Open(
            new JobOpenInput(
                Guid.NewGuid(),
                "1042",
                customer,
                vehicle,
                new JobIntakeDetails(42500, 4, "Brake squeal", "Check pads", "Spare wheel", "Scratch on bumper"),
                new DateOnly(2026, 12, 20),
                null,
                new JobActor(Guid.NewGuid(), WorkshopRole.Adviser)),
            Now).Value;

        var chosen = JobPhoto.Create(
            Guid.NewGuid(),
            opened.Job,
            new Domain.Photos.PhotoDetails(
                PhotoKind.FuelGauge,
                new Domain.Photos.PhotoFile(new string('a', 64), 120_000, 800, 600, 15_000),
                new Domain.Photos.PhotoEvidence(Now, PhotoTimeSource.File, 9.9312m, 76.2673m, 8.5m, PhotoLocationSource.Device)),
            Guid.NewGuid(),
            Now).Value;

        var content = IntakeReceiptContentV1.Build(workshop, opened.Job, opened.Intake, [chosen]);
        var json = JsonSerializer.Serialize(content);

        Assert.DoesNotContain("ravi.secret@gmail.com", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("9.9312", json, StringComparison.Ordinal);
        Assert.DoesNotContain("76.2673", json, StringComparison.Ordinal);
        var singlePhoto = Assert.Single(content.Photos);
        Assert.Equal(chosen.Id, singlePhoto.SourcePhotoId);
    }

    [Fact]
    public void CustomerEmail_NormalizesValidatesAllowsDuplicatesAndMasksSafely()
    {
        var workshopId = Guid.NewGuid();
        var withoutEmail = Customer.Create(workshopId, "Asha", "9847011111", Now);
        Assert.False(withoutEmail.IsError);
        Assert.Null(withoutEmail.Value.Email);

        var first = Customer.Create(workshopId, "Ravi", "9847022222", Now, "  Ravi.Kumar@Gmail.COM  ");
        var second = Customer.Create(workshopId, "Meera", "9847033333", Now, "ravi.kumar@gmail.com");
        Assert.False(first.IsError);
        Assert.False(second.IsError);
        Assert.Equal("ravi.kumar@gmail.com", first.Value.Email);
        Assert.Equal(first.Value.Email, second.Value.Email);

        Assert.Equal(
            GarageErrors.Customer.InvalidEmail.Code,
            Customer.Create(workshopId, "Bad", "9847044444", Now, "not-an-email").FirstError.Code);
        Assert.Equal(
            GarageErrors.Customer.InvalidEmail.Code,
            Customer.Create(workshopId, "Inject", "9847044444", Now, "a@b.com\r\nBcc:x@y.com").FirstError.Code);
        Assert.Equal("r•••@g•••.com", ContactNormalization.MaskEmail("ravi.kumar@gmail.com"));
    }

    [Fact]
    public void DocumentLink_EnforcesLifetimeDeliveryShorteningAndLockouts()
    {
        var baseInput = new DocumentLinkCreateInput(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new string('1', 64),
            "ravi@gmail.com",
            new string('2', 64),
            30,
            7,
            Guid.NewGuid(),
            Now);

        Assert.Equal(
            GarageErrors.DocumentLink.InvalidLifetime.Code,
            DocumentLink.Create(baseInput with { ExpiresInDays = 0 }).FirstError.Code);
        Assert.Equal(
            GarageErrors.DocumentLink.InvalidLifetime.Code,
            DocumentLink.Create(baseInput with { ExpiresInDays = 61 }).FirstError.Code);
        Assert.Equal(
            GarageErrors.DocumentLink.EmailRequired.Code,
            DocumentLink.Create(baseInput with { RecipientEmail = "  " }).FirstError.Code);

        var link = DocumentLink.Create(baseInput).Value;
        Assert.Equal(Now.AddDays(30), link.EndsAt);

        // Delivery 10 days after creation with 7-day setting shortens ends_at to day 17.
        Assert.True(link.ApplyJobDelivered(Now.AddDays(10)));
        Assert.Equal(Now.AddDays(17), link.EndsAt);

        // A later delivery date never lengthens ends_at.
        Assert.False(link.ApplyJobDelivered(Now.AddDays(25)));
        Assert.Equal(Now.AddDays(17), link.EndsAt);

        // 10 wrong tries lock for 1 hour; 30 in a day lock until resend.
        for (var i = 1; i <= 9; i++)
        {
            Assert.Equal(WrongCodeOutcome.Wrong, link.RecordWrongCode(Now.AddMinutes(i)));
        }

        Assert.Equal(WrongCodeOutcome.LockedForHour, link.RecordWrongCode(Now.AddMinutes(10)));
        Assert.True(link.IsLocked(Now.AddMinutes(69)));
        Assert.False(link.IsLocked(Now.AddMinutes(71)));

        for (var i = 11; i <= 29; i++)
        {
            link.RecordWrongCode(Now.AddHours(2).AddMinutes(i));
        }

        Assert.Equal(WrongCodeOutcome.LockedUntilResend, link.RecordWrongCode(Now.AddHours(3)));
        Assert.True(link.LockedUntilResend);
        Assert.True(link.IsLocked(Now.AddDays(5)));

        // Staff resend clears the lock and replaces the code hash.
        Assert.False(link.ReplaceAccessCode(new string('3', 64), Now.AddHours(4)).IsError);
        Assert.False(link.LockedUntilResend);
        Assert.False(link.IsLocked(Now.AddHours(4)));

        // A six-digit code allows five wrong tries in all, however slowly, and they still count once it goes by email.
        Assert.False(link.ReplaceAccessCode(new string('4', 64), Now.AddHours(5), "+919000011111").IsError);
        for (var i = 1; i <= 4; i++)
        {
            Assert.Equal(WrongCodeOutcome.Wrong, link.RecordWrongCode(Now.AddDays(i), isShortCode: true));
        }

        Assert.False(link.FallBackToEmail(new string('3', 64), Now.AddDays(5)));
        Assert.True(link.FallBackToEmail(new string('4', 64), Now.AddDays(5)));
        Assert.Equal(new string('4', 64), link.AccessCodeHash);
        Assert.False(link.IsSentByMessage);
        Assert.Equal(WrongCodeOutcome.LockedUntilResend, link.RecordWrongCode(Now.AddDays(6), isShortCode: true));
        Assert.True(link.IsLocked(Now.AddDays(7)));
    }
}
