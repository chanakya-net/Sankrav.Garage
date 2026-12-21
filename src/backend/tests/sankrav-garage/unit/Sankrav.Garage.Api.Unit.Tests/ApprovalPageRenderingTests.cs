using Sankrav.Garage.Application.Abstractions.Approvals;
using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Infrastructure.Documents;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class ApprovalPageRenderingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 30, 0, TimeSpan.Zero);

    public static TheoryData<string> Languages => [.. WorkLocalizer.Languages];

    [Theory]
    [MemberData(nameof(Languages))]
    public void DecideStep_SaysEstimateNotInvoice_GivesTheRoughTotal_AndThePromise(string language)
    {
        var html = new ApprovalPageRenderer().Render(new ApprovalPageModel(
            ApprovalPageKind.Decide,
            "token-value",
            language,
            "Apex Motors",
            View()));
        var work = WorkLocalizer.For(language);
        Assert.Contains(DocumentLocalizer.For(language).NotAnInvoice, html, StringComparison.Ordinal);
        Assert.Contains(work.EstimateTitle, html, StringComparison.Ordinal);
        Assert.Contains(work.FinalAmountPromise, html, StringComparison.Ordinal);
        Assert.Contains(WorkLocalizer.Money(35_000), html, StringComparison.Ordinal);
        Assert.Contains(WorkLocalizer.Money(325_000), html, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(work.FinalAmountPromise));
    }

    [Fact]
    public void ConfirmStep_RepeatsThePromise_AndNeutralPageNamesNoWorkshop()
    {
        var renderer = new ApprovalPageRenderer();
        var confirm = renderer.Render(new ApprovalPageModel(ApprovalPageKind.Confirm, "t", "en-IN", "Apex Motors", View(), []));
        Assert.Contains(WorkLocalizer.For("en-IN").FinalAmountPromise, confirm, StringComparison.Ordinal);

        var neutral = renderer.Render(new ApprovalPageModel(ApprovalPageKind.Unavailable, "t", "en-IN"));
        Assert.DoesNotContain("Apex Motors", neutral, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", neutral, StringComparison.Ordinal);
    }

    private static PublicApprovalView View() =>
        new(
            "Apex Motors",
            "+91 98470 00001",
            "1042",
            "KL 07 AB 1234",
            "Maruti Swift",
            2,
            Now,
            "Asia/Kolkata",
            [new(Guid.NewGuid(), JobLineKind.Part, "Oil filter", "pc", "1", 35_000, 35_000, "Torn", "Oil leaks", null, null)],
            [],
            290_000,
            null,
            null);
}
