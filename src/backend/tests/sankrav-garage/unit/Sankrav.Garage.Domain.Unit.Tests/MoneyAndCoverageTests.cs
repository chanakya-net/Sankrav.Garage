using System.Text.Json;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Money;
using Sankrav.Garage.Domain.Work;

namespace Sankrav.Garage.Domain.Unit.Tests;

/// <summary>Money rules from the shared contract file, and the approval coverage rules behind every Stage 5 screen.</summary>
public sealed class MoneyAndCoverageTests
{
    private static readonly JsonElement Contract = JsonElement.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "money-v1.json")));

    [Fact]
    public void ParseQuantity_MatchesSharedContract()
    {
        foreach (var testCase in Contract.GetProperty("parseQuantity").EnumerateArray())
        {
            var text = testCase.GetProperty("text").GetString();
            var valid = testCase.GetProperty("valid").GetBoolean();
            var parsed = MoneyMath.TryParseQuantity(text, out var quantity)
                && (quantity < 0 ? MoneyMath.IsValidCorrection(quantity) : MoneyMath.IsValidQuantity(quantity));
            Assert.True(valid == parsed, $"Quantity '{text}' should be {(valid ? "valid" : "refused")}.");
            if (valid)
            {
                Assert.Equal(testCase.GetProperty("normalized").GetString(), MoneyMath.FormatQuantity(quantity));
            }
        }
    }

    [Fact]
    public void LineTotals_RoundOnceHalfAwayFromZero_MatchSharedContract()
    {
        foreach (var testCase in Contract.GetProperty("lineTotals").EnumerateArray())
        {
            Assert.True(MoneyMath.TryParseQuantity(testCase.GetProperty("quantity").GetString(), out var quantity));
            var total = MoneyMath.LineTotal(quantity, testCase.GetProperty("unitPricePaise").GetInt64());
            Assert.Equal(testCase.GetProperty("totalPaise").GetInt64(), total);
        }
    }

    [Theory]
    [InlineData("estimateV1", "estimateV1TotalPaise")]
    [InlineData("estimateV2", "estimateV2TotalPaise")]
    [InlineData("completion", "completionTotalPaise")]
    public void WorkedExample_TotalsMatchDesign(string linesKey, string totalKey)
    {
        var example = Contract.GetProperty("workedExample");
        var lines = example.GetProperty(linesKey).EnumerateArray()
            .Select(l => (decimal.Parse(l.GetProperty("quantity").GetString()!, System.Globalization.CultureInfo.InvariantCulture),
                l.GetProperty("unitPricePaise").GetInt64()))
            .ToList();
        Assert.Equal(example.GetProperty(totalKey).GetInt64(), MoneyMath.Total(lines));
    }

    [Fact]
    public void Coverage_UnpricedAndUnansweredLinesNeedApproval()
    {
        Assert.Equal(LineApprovalStatus.NotPriced, ApprovalCoverage.Evaluate(Line(4, null, 0, null)).Status);
        var fresh = ApprovalCoverage.Evaluate(Line(4, 60_000, 0, null));
        Assert.Equal((LineApprovalStatus.NeedsApproval, LineApprovalNeed.NewLine), (fresh.Status, fresh.Need));
    }

    [Fact]
    public void Coverage_LessOfTheSameWorkStaysCovered_MoreOrDearerNeedsAskingAgain()
    {
        var approved = Approved(4, 60_000);
        Assert.Equal(LineApprovalStatus.Covered, ApprovalCoverage.Evaluate(Line(3.5m, 60_000, 3.5m, approved)).Status);
        Assert.Equal(LineApprovalStatus.Covered, ApprovalCoverage.Evaluate(Line(4, 55_000, 0, approved)).Status);
        Assert.Equal(LineApprovalNeed.MoreQuantity, ApprovalCoverage.Evaluate(Line(5, 60_000, 0, approved)).Need);
        Assert.Equal(LineApprovalNeed.HigherPrice, ApprovalCoverage.Evaluate(Line(4, 65_000, 0, approved)).Need);
        Assert.Equal(LineApprovalNeed.UsedMoreThanApproved, ApprovalCoverage.Evaluate(Line(4, 60_000, 4.5m, approved)).Need);
    }

    [Fact]
    public void Coverage_DeclinedStaysDeclinedUntilTheWorkChanges_AndMarksTheJob()
    {
        var declined = new LineDecision(ApprovalLineDecision.Declined, 1, 35_000, "hash", DateTimeOffset.UnixEpoch);
        var same = ApprovalCoverage.Evaluate(Line(1, 35_000, 0, declined));
        Assert.Equal(LineApprovalStatus.Declined, same.Status);
        Assert.Equal(LineApprovalNeed.ChangedAfterDecline, ApprovalCoverage.Evaluate(Line(1, 30_000, 0, declined)).Need);
        Assert.Equal(JobApprovalState.CustomerDeclinedSome, ApprovalCoverage.JobState([same]));

        // A line still waiting for approval is never hidden behind a declined one.
        Assert.Equal(
            JobApprovalState.WaitingForApproval,
            ApprovalCoverage.JobState([same, ApprovalCoverage.Evaluate(Line(1, 100, 0, null))]));
    }

    [Fact]
    public void ApprovedTotal_UsesApprovedQuantityAndPrice_NotWhatIsPlannedNow()
    {
        var lines = new[]
        {
            Line(3.5m, 60_000, 3.5m, Approved(4, 60_000)),
            Line(1, 50_000, 1, Approved(1, 50_000)),
            Line(1, 35_000, 0, new LineDecision(ApprovalLineDecision.Declined, 1, 35_000, "hash", DateTimeOffset.UnixEpoch)),
        };
        Assert.Equal(290_000, ApprovalCoverage.ApprovedTotal(lines));
        Assert.True(ApprovalCoverage.IsChargeCovered(lines[0]));
        Assert.False(ApprovalCoverage.IsChargeCovered(lines[2]));
    }

    private static LineDecision Approved(decimal quantity, long price) =>
        new(ApprovalLineDecision.Approved, quantity, price, "hash", DateTimeOffset.UnixEpoch);

    private static CoverageLine Line(decimal planned, long? price, decimal used, LineDecision? latest) =>
        new(Guid.NewGuid(), planned, price, used, "hash", latest);
}
