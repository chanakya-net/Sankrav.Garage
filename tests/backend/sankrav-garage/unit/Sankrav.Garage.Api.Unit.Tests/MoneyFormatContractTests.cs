using System.Text.Json;
using Sankrav.Garage.Infrastructure.Documents;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>Rupee text on estimates, summaries, the approval page and emails matches the contract the PWA reads.</summary>
public sealed class MoneyFormatContractTests
{
    [Fact]
    public void Money_UsesIndianGrouping_MatchesSharedContract()
    {
        using var contract = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "money-v1.json")));
        foreach (var testCase in contract.RootElement.GetProperty("formatRupees").EnumerateArray())
        {
            Assert.Equal(testCase.GetProperty("text").GetString(), WorkLocalizer.Money(testCase.GetProperty("paise").GetInt64()));
        }
    }

    [Fact]
    public void EveryLanguageHasEveryApprovalPageAndEmailString()
    {
        foreach (var language in WorkLocalizer.Languages)
        {
            var strings = WorkLocalizer.For(language);
            foreach (var property in typeof(WorkStrings).GetProperties().Where(p => p.PropertyType == typeof(string)))
            {
                Assert.False(
                    string.IsNullOrWhiteSpace((string?)property.GetValue(strings)),
                    $"{language} is missing {property.Name}.");
            }

            var labelled = Enum.GetValues<Domain.Enums.EstimateLineChange>()
                .Where(c => c != Domain.Enums.EstimateLineChange.Unchanged);
            foreach (var change in labelled)
            {
                Assert.True(strings.Changes.ContainsKey(change), $"{language} is missing the {change} label.");
            }
        }

        Assert.Equal(9, WorkLocalizer.Languages.Count);
    }
}
