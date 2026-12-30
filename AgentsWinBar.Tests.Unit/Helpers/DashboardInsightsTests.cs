using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DashboardInsightsTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);

    private static DashboardProvider Provider(string id, decimal? cost = null, int days = 30, DateOnly? from = null, params (string Name, decimal? Cost)[] models) => new()
    {
        Id = id, DisplayName = id, Cost = cost is not { } spent ? null : new DashboardCost
        {
            RangeCost = spent, RangeDays = days, RangeCoveredFrom = from, TopModels = models.Select(m => new ModelCost { ModelName = m.Name, Cost = m.Cost }).ToArray()
        }
    };

    private static Dictionary<string, decimal> Prices(params (string Id, decimal Price)[] prices) => prices.ToDictionary(p => p.Id, p => p.Price);

    [TestMethod]
    public void SpendByProvider_SplitsThePeriodLargestFirst()
    {
        var rows = DashboardInsights.SpendByProvider([Provider("codex", 10), Provider("claude", 30), Provider("gemini", 0), Provider("claude:extra")], null, Today);

        rows.Select(r => (r.ProviderId, r.Percent, r.PlanMultiple)).Should().Equal(("claude", 75d, null), ("codex", 25d, null));
        DashboardInsights.SpendByProvider([Provider("claude", 0)], null, Today).Should().BeEmpty();
    }

    [TestMethod]
    public void SpendByProvider_ComparesWithThePriceOfTheSameDays()
    {
        double? Multiple(decimal cost, int days, DateOnly? from = null) =>
            DashboardInsights.SpendByProvider([Provider("claude", cost, days, from)], Prices(("claude", 200)), Today).Single().PlanMultiple;

        Multiple(1000, 30).Should().BeApproximately(5, 1e-9);
        Multiple(140, 7).Should().BeApproximately(3, 1e-9);
        // 90 days asked for, data for the last 15 (today included): half a month's price
        Multiple(1000, 90, Today.AddDays(-14)).Should().BeApproximately(10, 1e-9);
    }

    [TestMethod]
    public void SpendByModel_FoldsTheRestSoTheRowsAddUpToTheTotal()
    {
        var rows = DashboardInsights.SpendByModel(
        [
            Provider("claude", 70, models: [("opus", 50), ("sonnet", 12), ("haiku", 3)]),
            // 5 of these 30 have no model, and an unpriced model adds nothing
            Provider("codex", 30, models: [("gpt", 25), ("new", null)])
        ], 2);

        rows.Select(r => (r.Name, r.Cost)).Should().Equal(("opus", 50m), ("gpt", 25m), ("Other models", 25m));
        rows.Sum(r => r.Percent).Should().BeApproximately(100, 1e-9);
        rows[1].ProviderId.Should().Be("codex");
    }

    [TestMethod]
    public void SpendByModel_ADeepSeekRoute_KeepsARowOfItsOwn()
    {
        var rows = DashboardInsights.SpendByModel(
            [Provider("claude", 60, models: [("opus", 40), ("sonnet", 15), ("haiku", 5)]), Provider("deepseek:vercel", 2, models: [("deepseek/flash", 2)])], 2);

        rows.Select(r => (r.Name, r.Cost)).Should().Equal(("opus", 40m), ("sonnet", 15m), ("flash", 2m), ("Other models", 5m));
    }

    [TestMethod]
    public void AnAccountFirstUsedInsideThePeriod_PaysFromThen()
    {
        var route = Provider("deepseek:vercel", 4);
        route = route with { Cost = route.Cost! with { RangeFirstUse = Today.AddDays(-2) } };
        DashboardProvider[] accounts = [Provider("claude", 100), route];
        var prices = Prices(("claude", 20), ("deepseek:vercel", 5));

        var row = DashboardInsights.SpendByProvider(accounts, prices, Today)[1];
        row.PlanMultiple.Should().BeApproximately(8, 1e-9);
        row.FirstUse.Should().Be(Today.AddDays(-2));
        DashboardInsights.Value(accounts, prices, Today)!.Multiple.Should().BeApproximately(104 / 20.5, 1e-9);
    }

    [TestMethod]
    public void SpendByModel_WhenEverythingFits_HasNoOtherRow() =>
        DashboardInsights.SpendByModel([Provider("claude", 10, models: [("opus", 10)])], 4).Select(r => r.Name).Should().Equal("opus");

    [TestMethod]
    public void SpendByDay_LinesTheProvidersDaysUp()
    {
        DashboardProvider Days(string id, params (int Ago, decimal Cost)[] days) => new()
        {
            Id = id, Cost = new DashboardCost { Daily = days.Select(d => new DailyCost { Date = Today.AddDays(-d.Ago), TotalCost = d.Cost }).ToArray() }
        };

        var result = DashboardInsights.SpendByDay([Days("claude", (2, 5), (1, 6), (0, 7)), Provider("claude:extra"), Days("codex", (0, 3))]);

        result.Select(d => d.Date).Should().Equal(Today.AddDays(-2), Today.AddDays(-1), Today);
        result[^1].Costs.Should().Equal(7m, 3m);
        result[^1].Total.Should().Be(10);
        result[0].Costs.Should().Equal(5m, 0m);
        DashboardInsights.SpendByDay([Provider("claude")]).Should().BeEmpty();
    }

    [TestMethod]
    public void Value_CountsEveryPricedPlanAgainstAllTheUse()
    {
        var value = DashboardInsights.Value([Provider("claude", 900), Provider("claude:extra"), Provider("codex", 300)],
            Prices(("claude", 200), ("claude:extra", 20), ("codex", 80)), Today)!;

        value.MonthlyTotal.Should().Be(300);
        value.Multiple.Should().BeApproximately(4, 1e-9);
    }

    [TestMethod]
    public void Value_UntilEveryAccountWithCostHasAPrice_IsNull()
    {
        DashboardProvider[] providers = [Provider("claude", 900), Provider("codex", 300)];

        DashboardInsights.Value(providers, Prices(("claude", 200)), Today).Should().BeNull();
        DashboardInsights.Value(providers, null, Today).Should().BeNull();
        DashboardInsights.Value([Provider("claude:extra")], Prices(("claude:extra", 20)), Today).Should().BeNull();
    }

    [TestMethod]
    public void Value_AFreeAccountHasAPriceButNoMultipleOfItsOwn()
    {
        DashboardProvider[] providers = [Provider("claude", 900), Provider("gemini", 100)];
        var prices = Prices(("claude", 100), ("gemini", 0));

        DashboardInsights.Value(providers, prices, Today)!.Multiple.Should().BeApproximately(10, 1e-9);
        DashboardInsights.SpendByProvider(providers, prices, Today).Select(r => r.PlanMultiple).Should().Equal(9d, null);
        DashboardInsights.Value(providers, Prices(("claude", 0), ("gemini", 0)), Today).Should().BeNull();
    }

    [TestMethod]
    [DataRow(0.74, "0.7x")]
    [DataRow(5.94, "5.9x")]
    [DataRow(12.4, "12x")]
    [DataRow(4143, "4,143x")]
    public void MultipleText_DropsTheDecimalFromTenUp(double multiple, string expected) => DashboardInsights.MultipleText(multiple).Should().Be(expected);

    [TestMethod]
    [DataRow(1, "Today", "Today")]
    [DataRow(7, "Last 7 days", "7 days")]
    [DataRow(90, "Last 90 days", "90 days")]
    public void RangeLabel_NamesThePeriod(int days, string label, string shortLabel)
    {
        DashboardInsights.RangeLabel(days).Should().Be(label);
        DashboardInsights.RangeShortLabel(days).Should().Be(shortLabel);
    }

    [TestMethod]
    public void TrendText_SaysUpDownOrAboutTheSame()
    {
        DashboardInsights.TrendText(123, 100, 7).Should().Be("Up 23% on the previous 7 days");
        DashboardInsights.TrendText(80, 100, 30).Should().Be("Down 20% on the previous 30 days");
        DashboardInsights.TrendText(102, 100, 30).Should().Be("About the same as the previous 30 days");
        DashboardInsights.TrendText(1200, 100, 7).Should().Be("12x the previous 7 days");
    }

    [TestMethod]
    public void TrendText_WithinOneUnfinishedDaysPart_IsNoChange()
    {
        // Today is only part-way through: of 7 days it can hide 14%
        DashboardInsights.TrendText(88, 100, 7).Should().Be("About the same as the previous 7 days");
        DashboardInsights.TrendText(88, 100, 30).Should().Be("Down 12% on the previous 30 days");
    }

    [TestMethod]
    public void TrendText_Today_StatesYesterdayInsteadOfATrend()
    {
        DashboardInsights.TrendText(20, 112.3m, 1).Should().Be("$112.30 yesterday");
        DashboardInsights.TrendDirection(20, 112.3m, 1).Should().BeNull();
    }

    [TestMethod]
    public void TrendText_WhenPreviousUnknownOrZero_IsNull()
    {
        DashboardInsights.TrendText(10, null, 7).Should().BeNull();
        DashboardInsights.TrendText(10, 0, 7).Should().BeNull();
        DashboardInsights.ChangePercent(10, 0).Should().BeNull();
    }

    [TestMethod]
    public void TrendShort_NamesWhatItComparesWith()
    {
        DashboardInsights.TrendShort(123, 100, 7).Should().Be("23% vs prior 7 days");
        DashboardInsights.TrendShort(80, 100, 30).Should().Be("20% vs prior 30 days");
        DashboardInsights.TrendShort(102, 100, 30).Should().Be("Same as prior 30 days");
        DashboardInsights.TrendShort(1200, 100, 7).Should().Be("12x prior 7 days");
        DashboardInsights.TrendShort(10, null, 7).Should().BeEmpty();
        DashboardInsights.TrendShort(20, 112.3m, 1).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(123, 100, 7, "23%")]
    [DataRow(80, 100, 30, "20%")]
    [DataRow(102, 100, 30, "Same")]
    [DataRow(1200, 100, 7, "12x")]
    [DataRow(20, 112, 1, "")]
    public void TrendChange_WhenThereIsAPriorPeriod_ReturnsTheChangeAlone(int current, int previous, int days, string expected) =>
        DashboardInsights.TrendChange(current, previous, days).Should().Be(expected);

    [TestMethod]
    public void TrendChange_WhenNothingToCompareWith_ReturnsEmpty() =>
        DashboardInsights.TrendChange(10, null, 7).Should().BeEmpty();
}
