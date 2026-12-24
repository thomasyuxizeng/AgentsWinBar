using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class CostFormatterTests
{
    [TestMethod]
    [DataRow(0L, "0")]
    [DataRow(-1L, "0")]
    [DataRow(999L, "999")]
    [DataRow(15000L, "15K")]
    [DataRow(15340L, "15.3K")]
    [DataRow(226356190L, "226.4M")]
    [DataRow(2300000000L, "2.3B")]
    public void Tokens_WhenLarge_UsesCompactInvariantUnits(long tokens, string expected) =>
        CostFormatter.Tokens(tokens).Should().Be(expected);

    [TestMethod]
    public void Money_WhenUsd_UsesDollarsAndTwoDecimals() => CostFormatter.Money(20.755m).Should().Be("$20.76");

    [TestMethod]
    public void Money_FromAThousandUp_GroupsTheDigits() => CostFormatter.Money(1815.38m).Should().Be("$1,815.38");

    [TestMethod]
    public void Money_WhenOtherCurrency_KeepsItsCode() => CostFormatter.Money(4m, "EUR").Should().Be("EUR 4.00");

    [TestMethod]
    public void Summary_WhenDataPresent_HasBothPeriods()
    {
        var text = CostFormatter.Summary(new CostData { TodayCostUSD = 1.25m, TodayTokens = 15000, Last30DaysCostUSD = 12m, Last30DaysTokens = 218000000 });
        text.Should().Be("Today $1.25, 15K tokens · 30 days $12.00, 218M tokens");
    }

    [TestMethod]
    public void CardRows_WhenDataPresent_SeparatesPeriodsWithoutLosingTotals() =>
        CostFormatter.CardRows(new CostData { TodayCostUSD = 21.67m, TodayTokens = 76400000, Last30DaysCostUSD = 71.85m, Last30DaysTokens = 226356190 })
            .Should().Equal(("Today", "$21.67", "76.4M tokens"), ("30 days", "$71.85", "226.4M tokens"));

    [TestMethod]
    public void CardRows_WhenOtherCurrency_KeepsCurrencyOnBothRows() =>
        CostFormatter.CardRows(new CostData { CurrencyCode = "EUR", TodayTokens = 15000, Last30DaysCostUSD = 12m })
            .Should().Equal(("Today", "EUR 0.00", "15K tokens"), ("30 days", "EUR 12.00", "0 tokens"));

    [TestMethod]
    public void Coverage_LeavesOutZeroPartsAndGroupsDigits()
    {
        CostFormatter.Coverage(new CostCoverage { Priced = 1200, Estimated = 12 }).Should().Be("1,200 priced · 12 estimated");
        CostFormatter.Coverage(new CostCoverage()).Should().Be("—");
    }

    [TestMethod]
    [DataRow(842.1, "$842.10")]
    [DataRow(9999.99, "$9,999.99")]
    [DataRow(12345.6, "$12,346")]
    [DataRow(999999.4, "$999,999")]
    [DataRow(999999.5, "$1.00M")]
    [DataRow(2961234, "$2.96M")]
    public void ShortMoney_ShortensOnlyLargeAmounts(double value, string expected) =>
        CostFormatter.ShortMoney((decimal)value).Should().Be(expected);

    [TestMethod]
    public void ShortMoney_KeepsAnotherCurrencysName() => CostFormatter.ShortMoney(2_961_234m, "EUR").Should().Be("EUR 2.96M");
}
