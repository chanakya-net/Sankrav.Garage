using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Messages;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class JobMessageComposerTests
{
    private static readonly JobMessageFacts Facts = new("Apex Motors", "+91 98765 43210", "MH12AB1234", "JC-1042");

    [Fact]
    public void TheNewestRevision_IsFilledInTheTemplatesOwnOrder()
    {
        var content = JobMessageComposer.Compose(JobMessageKind.JobReceived, [Template(1), Template(3), Template(2)], Facts);

        Assert.NotNull(content);
        Assert.Equal(3, content.Revision);
        Assert.Equal(
            [
                new JobMessageField("workshop", "Apex Motors"),
                new JobMessageField("vehicle", "MH12AB1234"),
                new JobMessageField("job_number", "JC-1042"),
                new JobMessageField("phone", "+91 98765 43210"),
            ],
            content.Body);
    }

    /// <summary>Revision 1 as Meta approved it: four numbered Text fields of at most 64 characters.</summary>
    [Fact]
    public void TheApprovedNumberedTemplate_IsFilledByPosition()
    {
        var content = JobMessageComposer.Compose(JobMessageKind.JobReceived, [Numbered], Facts);

        Assert.Equal(
            [
                new JobMessageField("1", "Apex Motors"),
                new JobMessageField("2", "MH12AB1234"),
                new JobMessageField("3", "JC-1042"),
                new JobMessageField("4", "+91 98765 43210"),
            ],
            content!.Body);
        Assert.Equal(new string('x', 64), Compose(Facts with { WorkshopName = new string('x', 64) })!.Body[0].Value);
    }

    /// <summary>Only the workshop's name may be cut. A cut number or registration would be wrong.</summary>
    [Fact]
    public void ALongWorkshopName_IsShortened_AndNothingElseIs()
    {
        Assert.Equal(new string('x', 63) + "…", Compose(Facts with { WorkshopName = new string('x', 65) })!.Body[0].Value);
        Assert.Equal(new string('x', 62) + "…", Compose(Facts with { WorkshopName = new string('x', 62) + " motors" })!.Body[0].Value);
        Assert.Equal(new string('x', 62) + "…", Compose(Facts with { WorkshopName = new string('x', 62) + "🚗🚗" })!.Body[0].Value);
        Assert.Null(Compose(Facts with { WorkshopPhone = new string('9', 65) }));
    }

    [Theory]
    [InlineData(JobMessageKind.JobDelayed, "garage_job_delayed", "ready_date", "3 October 2026")]
    [InlineData(JobMessageKind.VehicleReady, "garage_vehicle_ready", null, null)]
    [InlineData(JobMessageKind.JobCancelled, "garage_job_cancelled", "job_number", "JC-1042")]
    public void EachKind_FillsItsOwnTemplate(JobMessageKind kind, string key, string? extra, string? value)
    {
        string[] fields = extra is null ? ["vehicle", "workshop", "phone"] : ["vehicle", "workshop", "phone", extra];
        var template = new MessageTemplate(key, "en-US", "Text", 1, "UTILITY")
        {
            Named = true,
            Body = [.. fields.Select(f => new MessageTemplateField(f, "Text", 64))],
        };
        var facts = Facts with { ReadyDate = new DateOnly(2026, 10, 3) };

        var content = JobMessageComposer.Compose(kind, [Numbered, template], facts);

        Assert.Equal(key, content!.TemplateKey);
        Assert.Equal(key, JobMessageComposer.TemplateOf(kind));
        Assert.Equal(value, content.Body.SingleOrDefault(f => f.Name == extra)?.Value);
        Assert.Null(JobMessageComposer.Compose(kind, [Numbered], facts));
        Assert.Equal(kind == JobMessageKind.JobDelayed, JobMessageComposer.Compose(kind, [template], Facts) is null);
    }

    [Fact]
    public void ATemplateThatDoesNotFit_IsNotSent()
    {
        var fits = Template(1);
        MessageTemplate[] unusable =
        [
            fits with { Key = "garage_intake_form" },
            fits with { Locale = "hi-IN" },
            fits with { Category = "MARKETING" },
            fits with { Named = false },
            fits with { Body = [.. fits.Body.Skip(1)] },
            fits with { Body = [.. fits.Body.Skip(1), new("workshop", "Reference", 200)] },
            Numbered with { Named = true },
            Numbered with { Body = [.. Numbered.Body.Skip(1)] },
            Numbered with { Body = [.. Numbered.Body.Reverse()] },
            Numbered with { Body = [.. Numbered.Body, new("5", "Text", 64)] },
            Numbered with { Body = [.. Numbered.Body.Take(3), new("4", "Reference", 64)] },
            fits with { Header = [new("workshop", "Text", 60)] },
            fits with { Buttons = [new(0, "URL", "https://garage.sankrav.com/a/", 64)] },
            fits with { Body = [.. fits.Body, new("price", "Text", 20)] },
            fits with { Body = [new("workshop", "Text", 5)] },
        ];

        Assert.All(unusable, t => Assert.Null(JobMessageComposer.Compose(JobMessageKind.JobReceived, [t], Facts)));
        Assert.Null(JobMessageComposer.Compose(JobMessageKind.JobReceived, [], Facts));
    }

    [Theory]
    [InlineData("Apex\nMotors")]
    [InlineData("https://apex.example")]
    [InlineData(" ")]
    [InlineData("Apex {Motors}")]
    [InlineData("OTP Motors")]
    [InlineData("Apex One-Time Password Shop")]
    public void AValueMessagesWouldRefuse_IsNotSent(string workshop) =>
        Assert.Null(Compose(Facts with { WorkshopName = workshop }));

    private static JobMessageContent? Compose(JobMessageFacts facts) =>
        JobMessageComposer.Compose(JobMessageKind.JobReceived, [Numbered], facts);

    private static readonly MessageTemplate Numbered = new("garage_job_received", "en-US", "Text", 1, "UTILITY")
    {
        Body = [new("1", "Text", 64), new("2", "Text", 64), new("3", "Text", 64), new("4", "Text", 64)],
    };

    private static MessageTemplate Template(int number) => new("garage_job_received", "en-US", "Text", number, "UTILITY")
    {
        Named = true,
        Body = [new("workshop", "Text", 200), new("vehicle", "Text", 40), new("job_number", "Text", 40), new("phone", "Text", 32)],
    };
}
